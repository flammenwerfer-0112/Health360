using System.Diagnostics;
using System.Text.Json.Nodes;
using Health360.Contracts.Nutrition;
using Health360.Contracts.Training;
using Health360.Domain.Nutrition;
using Health360.Domain.Training;
using Health360.Domain.Units;
using Health360.Sync.Tests.Support;
using PowerSync.Common.DB;

namespace Health360.Sync.Tests;

/// <summary>
/// Phase 0b exit criteria (PLAN.md §3), through the app's own .NET sync stack: a weigh-in recorded offline
/// reaches a second device within about 5 seconds of reconnecting, and user B never receives it. pgTAP
/// proves the RLS half; this proves the Sync Streams half. Each test
/// makes its own rows, so they pass in any order.
/// </summary>
[Trait("Category", "Sync")]
[Collection(SerialSync.Name)]
public sealed class TwoClientSyncTests(SyncFixture fx) : IClassFixture<SyncFixture>, IAsyncLifetime
{
    private Device A1 => fx.A1;

    private Device A2 => fx.A2;

    private Device B => fx.B;

    public ValueTask InitializeAsync()
    {
        Assert.SkipUnless(SyncBackend.Enabled, $"Set {SyncBackend.EnableVariable}=1 and the stack's settings to run the sync tests.");
        return ValueTask.CompletedTask;
    }

    public async ValueTask DisposeAsync()
    {
        if (!SyncBackend.Enabled)
        {
            return;
        }

        // A test that failed while a device was offline mustn't leave it offline for the next one.
        foreach (var device in new[] { A1, A2, B })
        {
            await device.ConnectAsync();
        }
    }

    [Fact]
    public async Task EachDeviceStartsWithOnlyItsOwnProfileAndHousehold()
    {
        Assert.Equal([fx.Alex.ProfileId], await IdsAsync(A1, "SELECT id AS Id FROM profiles"));
        Assert.Equal([fx.Alex.ProfileId], await IdsAsync(A2, "SELECT id AS Id FROM profiles"));
        Assert.Equal([fx.Blake.ProfileId], await IdsAsync(B, "SELECT id AS Id FROM profiles"));
        Assert.Equal([fx.Blake.ProfileId], await IdsAsync(B, "SELECT profile_id AS Id FROM household_members"));
    }

    [Fact]
    public async Task AnOfflineWeighInReachesTheSecondDeviceWithinAboutFiveSeconds()
    {
        await A1.DrainAsync();
        await A1.DisconnectAsync();
        var id = await A1.AddWeightAsync(80.5);
        Assert.Equal(1, await A1.PendingAsync());

        var elapsed = Stopwatch.StartNew();
        await A1.Local.ConnectAsync(fx.Alex.UserId);
        await Wait.ForAsync(A2.MeasurementsAsync, rows => rows.Any(r => r.Id == id), TimeSpan.FromSeconds(15));
        elapsed.Stop();

        Assert.True(elapsed.Elapsed < TimeSpan.FromSeconds(5), $"Took {elapsed.Elapsed.TotalSeconds:0.0} s.");
        Assert.Equal(80.5, (await A2.MeasurementsAsync()).Single(r => r.Id == id).Value);
        await A1.DrainAsync();
    }

    // PowerSync.Common 1.0.0 dropped an upload request that arrived while an upload pass was finishing, and a weigh-in
    // written right after the previous one was sent often landed there and stayed unsent. 1.0.1 queues the request.
    [Fact]
    public async Task AWeighInRightAfterTheLastOneWasSentStillUploadsWhileConnected()
    {
        await A1.DrainAsync();
        var ids = new List<string>();
        for (var i = 0; i < 30; i++)
        {
            ids.Add(await A1.AddWeightAsync(70 + i));
            await Wait.ForAsync(A1.PendingAsync, n => n == 0, TimeSpan.FromSeconds(10));
        }

        // Leaving the queue isn't enough: a rejected write leaves it too. Each must have been accepted.
        foreach (var id in ids)
        {
            Assert.Empty(await IdsAsync(A1, "SELECT row_id AS Id FROM failed_uploads WHERE row_id = ?", id));
            await A1.SyncedAsync("measurements", id);
        }
    }

    [Fact]
    public async Task UserBNeverReceivesAnotherUsersRows()
    {
        var alexs = await A1.AddWeightAsync(81);
        await A2.SyncedAsync("measurements", alexs);

        // B records a weight of its own and waits for the server's copy. Once it has it, B's stream has
        // caught up past A's write, so anything of A's that leaked would be here too.
        var blakes = await B.AddWeightAsync(70);
        await B.SyncedAsync("measurements", blakes);

        Assert.All(await B.MeasurementsAsync(), r => Assert.Equal(fx.Blake.ProfileId, r.ProfileId));
        Assert.DoesNotContain(await B.MeasurementsAsync(), r => r.Id == alexs);
        Assert.Empty(await IdsAsync(B, "SELECT id AS Id FROM profiles WHERE id = ?", fx.Alex.ProfileId));
        Assert.Empty(await IdsAsync(B, "SELECT row_id AS Id FROM ps_oplog WHERE row_id = ?", alexs));
        Assert.DoesNotContain(await A2.MeasurementsAsync(), r => r.Id == blakes);
    }

    [Fact]
    public async Task OfflineWorkoutsAndCardioSnapshotsSyncOnlyToTheOwner()
    {
        await A1.DrainAsync();
        await A1.DisconnectAsync();
        var profile = fx.Alex.ProfileId;
        var household = (await IdsAsync(A1, "SELECT household_id AS Id FROM household_members WHERE profile_id = ?", profile)).First();
        var exercise = await ExerciseLibrary.AddCustomAsync(A1.Db, household, "Sync test squat", "weight_reps", ["barbell"], ["quadriceps"], TimeProvider.System);
        var session = await WorkoutLog.StartAsync(A1.Db, profile, null, "kg", TimeProvider.System);
        await WorkoutLog.AddExerciseAsync(A1.Db, profile, session, exercise, "kg", TimeProvider.System);
        var logged = Assert.Single(await WorkoutLog.ExercisesAsync(A1.Db, profile, session));
        var set = Assert.Single(logged.Sets);
        await WorkoutLog.UpdateSetAsync(A1.Db, profile, set.Id, new SetEntry(5, 225, "lb"), TimeProvider.System);
        await WorkoutLog.CompleteSetAsync(A1.Db, profile, set.Id, TimeProvider.System);
        await WorkoutLog.FinishAsync(A1.Db, profile, session, TimeProvider.System);
        var cardio = await CardioLog.SaveAsync(A1.Db, profile, new CardioEntry("18240", 1800, Rpe: 5, Elevation: 120, ElevationUnit: "ft"),
            new CardioPhysiology(80, null, null), null, TimeProvider.System);
        var day = DateOnly.FromDateTime(TimeProvider.System.GetLocalNow().DateTime);
        var expected = (await CardioLog.SessionsAsync(A1.Db, profile, day.AddDays(-1), day)).Single(s => s.Id == cardio).Estimate!;
        await A1.ConnectAsync();
        await A1.DrainAsync();
        await A2.SyncedAsync("set_logs", set.Id);
        await A2.SyncedAsync("cardio_estimates", cardio);
        var actualSet = Assert.Single(Assert.Single(await WorkoutLog.ExercisesAsync(A2.Db, profile, session)).Sets);
        Assert.True(Quantity.CanonicalEquals(225 * 0.45359237, actualSet.WeightKg!.Value));
        Assert.True(actualSet.Completed);
        var actual = (await CardioLog.SessionsAsync(A2.Db, profile, day.AddDays(-1), day)).Single(s => s.Id == cardio).Estimate!;
        Assert.Equal(expected.Fuel, actual.Fuel);
        Assert.Equal(expected.Kcal, actual.Kcal);
        Assert.Equal(2, actual.Version);
        // The summary another device sees must keep the version-2 fields the server's privacy trigger rewrites.
        var summary = CardioJson.Parse(await A2.Db.Get("SELECT energy_estimate FROM workout_sessions WHERE id = ?", [cardio], row => row.GetString("energy_estimate")))!;
        Assert.NotNull(summary.Fuel);
        Assert.NotNull(summary.Intensity);
        Assert.Equal((expected.Fuel, expected.Intensity, expected.ElevationMetres, expected.Entry.Elevation, expected.Entry.ElevationUnit),
            (summary.Fuel, summary.Intensity, summary.ElevationMetres, summary.Entry.Elevation, summary.Entry.ElevationUnit));
        var marker = await B.AddWeightAsync(70);
        await B.SyncedAsync("measurements", marker);
        Assert.Empty(await IdsAsync(B, "SELECT id AS Id FROM workout_sessions WHERE id IN (?, ?)", session, cardio));
        Assert.Empty(await IdsAsync(B, "SELECT id AS Id FROM cardio_estimates WHERE id = ?", cardio));
        foreach (var id in new[] { exercise, session, logged.Id, set.Id, cardio })
        {
            Assert.Empty(await FailedAsync(A1, id));
        }
    }

    [Fact]
    public async Task ProfileEditsUploadWithServerTypes()
    {
        // jsonb goes up as an object, not a string of JSON, and the server recomputes the canonical
        // height from what was entered (the 1 cm sent here is overwritten).
        await A1.Db.Execute(
            "UPDATE profiles SET unit_prefs = ?, height = 70, height_unit = 'in', height_cm = 1 WHERE id = ?",
            ["""{"load":"lb"}""", fx.Alex.ProfileId]);
        await A1.DrainAsync();

        var row = await Wait.ForAsync(
            () => A2.Db.Get<ProfileRow>("SELECT unit_prefs AS UnitPrefs, height_cm AS HeightCm FROM profiles"),
            r => r.HeightCm > 100);
        Assert.Equal("""{"load":"lb"}""", JsonNode.Parse(row.UnitPrefs!)!.ToJsonString());
        Assert.Equal(177.8, row.HeightCm!.Value, 10);
        Assert.Empty(await FailedAsync(A1, fx.Alex.ProfileId));
    }

    [Fact]
    public async Task SettingsChangedOnTwoDevicesBothSurvive()
    {
        // A2 changes its units while offline; meanwhile A1 turns the medication flag on and it reaches the
        // server. When A2 reconnects, its upload carries only unit_prefs, so the flag isn't undone.
        await A2.DrainAsync();
        await A2.DisconnectAsync();
        await A2.Db.Execute("UPDATE profiles SET unit_prefs = ? WHERE id = ?", ["""{"distance":"mi"}""", fx.Alex.ProfileId]);
        await Profiles.SetHeartRateLoweringMedicationAsync(A1.Db, fx.Alex.ProfileId, true);
        await A1.DrainAsync();

        await A2.ConnectAsync();
        await A2.DrainAsync();

        foreach (var device in new[] { A1, A2 })
        {
            var row = await Wait.ForAsync(
                () => device.Db.Get<SettingsRow>(
                    "SELECT unit_prefs AS UnitPrefs, takes_hr_lowering_medication AS Flag FROM profiles WHERE id = ?", [fx.Alex.ProfileId]),
                r => r.Flag == 1 && r.UnitPrefs is not null && r.UnitPrefs.Contains("\"mi\"", StringComparison.Ordinal));
            Assert.Equal(1, row.Flag);
        }

        Assert.Empty(await FailedAsync(A1, fx.Alex.ProfileId));
        Assert.Empty(await FailedAsync(A2, fx.Alex.ProfileId));

        // Leave Alex's profile as other tests expect it.
        await Profiles.SetHeartRateLoweringMedicationAsync(A1.Db, fx.Alex.ProfileId, false);
        await A1.DrainAsync();
    }

    [Fact]
    public async Task MeasurementsSyncToTheOwnersDevicesWithServerCanonicalValuesAndNeverToB()
    {
        // A DEXA scan, one value in it entered in lb, and pace zones in seconds per mile. The client sends a
        // wrong canonical value and category; the server recomputes both and sync brings its values back.
        var group = Guid.CreateVersion7().ToString();
        var weight = Guid.CreateVersion7().ToString();
        var zones = Guid.CreateVersion7().ToString();
        await A1.Db.Execute(
            "INSERT INTO measurement_groups (id, profile_id, kind, measured_at, local_date, device_make) VALUES (?, ?, 'dexa', ?, '2026-10-31', 'Hologic')",
            [group, fx.Alex.ProfileId, "2026-10-31T07:00:00Z"]);
        await A1.Db.Execute(
            """
            INSERT INTO measurements (id, profile_id, metric_code, category, value, unit, value_canonical, measured_at, local_date, group_id, source, method)
            VALUES (?, ?, 'lean_mass', 'physiology', 181.3, 'lb', -1, ?, '2026-10-31', ?, 'lab', 'dexa')
            """,
            [weight, fx.Alex.ProfileId, "2026-10-31T07:00:00Z", group]);
        await A1.Db.Execute(
            """
            INSERT INTO zone_sets (id, profile_id, sport, metric, basis, boundaries, unit, boundaries_canonical, effective_from)
            VALUES (?, ?, 'run', 'pace', 'custom', '[600, 540]', 's_per_mi', '[]', '2026-10-31')
            """,
            [zones, fx.Alex.ProfileId]);
        await A1.DrainAsync();
        Assert.Empty(await FailedAsync(A1, weight));
        Assert.Empty(await FailedAsync(A1, zones));

        var row = await Wait.ForAsync(
            () => A2.Db.GetOptional<MeasurementRow>(
                "SELECT value AS Value, unit AS Unit, value_canonical AS ValueCanonical, category AS Category, group_id AS GroupId FROM measurements WHERE id = ?",
                [weight]),
            r => r is { ValueCanonical: > 0 });
        Assert.Equal((181.3, "lb", "body", group), (row!.Value, row.Unit, row.Category, row.GroupId));
        // The server stores Domain's exact double (pgTAP and CanonicalUnitParityTests check that). PowerSync
        // delivers double precision columns rounded to 15 significant digits, so the device copy of
        // 82.23629668100001 kg is 82.236296681: equal well within Quantity.CanonicalEquals' tolerance.
        var expected = Conversion.Convert(181.3, Unit.Pound, Unit.Kilogram);
        Assert.InRange(row.ValueCanonical, expected * (1 - 1e-14), expected * (1 + 1e-14));
        await A2.SyncedAsync("measurement_groups", group);

        var canonical = await Wait.ForAsync(
            () => A2.Db.GetOptional<ZoneRow>("SELECT boundaries_canonical AS BoundariesCanonical FROM zone_sets WHERE id = ?", [zones]),
            r => r is { BoundariesCanonical: not null and not "[]" });
        Assert.Equal(
            [Pace.ToSecondsPerKm(600, PaceUnit.MinutesPerMile), Pace.ToSecondsPerKm(540, PaceUnit.MinutesPerMile)],
            System.Text.Json.JsonSerializer.Deserialize<double[]>(canonical!.BoundariesCanonical!)!);

        // B's own write coming back means B's stream has caught up past A's; nothing of A's arrived.
        var marker = await B.AddWeightAsync(70);
        await B.SyncedAsync("measurements", marker);
        foreach (var (table, id) in new[] { ("measurement_groups", group), ("measurements", weight), ("zone_sets", zones) })
        {
            Assert.Empty(await IdsAsync(B, $"SELECT id AS Id FROM {table} WHERE id = ?", id));
            Assert.Empty(await IdsAsync(B, "SELECT row_id AS Id FROM ps_oplog WHERE row_id = ?", id));
        }

        // Metric definitions are reference data: every signed-in device has them.
        Assert.NotEmpty(await IdsAsync(B, "SELECT id AS Id FROM metric_definitions WHERE code = 'weight'"));
    }

    [Fact]
    public async Task PinsSetOfflineOnTwoDevicesConvergeOnOneRowOutliveTheirValueAndNeverReachB()
    {
        var profile = fx.Alex.ProfileId;
        var pinId = MetricPins.IdFor(profile, "max_hr");
        var measured = Guid.CreateVersion7().ToString();
        await A1.Db.Execute(
            """
            INSERT INTO measurements (id, profile_id, metric_code, category, value, unit, value_canonical, measured_at, local_date, source)
            VALUES (?, ?, 'max_hr', 'physiology', 190, 'bpm', 190, '2026-10-01T07:00:00Z', '2026-10-01', 'lab')
            """,
            [measured, profile]);
        await A1.DrainAsync();
        await A2.SyncedAsync("measurements", measured);
        await Wait.ForAsync(() => IdsAsync(A2, "SELECT id AS Id FROM metric_definitions WHERE code = 'max_hr'"), ids => ids.Length == 1);

        // Both of Alex's devices pin max HR while A2 is offline: A1 the measurement, A2 the estimate. The id is
        // derived from the profile and metric, so A2's upload upserts the row A1 made rather than being rejected
        // as a second pin for the metric. The later upload wins, on both devices.
        await A2.DrainAsync();
        await A2.DisconnectAsync();
        await MetricPins.PinEstimateAsync(A2.Db, profile, "max_hr", TimeProvider.System);
        Assert.True(await A2.PendingAsync() > 0, $"A2 straight after its offline pin: {await DescribeAsync(A2, profile)}");
        await MetricPins.PinMeasurementAsync(A1.Db, profile, measured, TimeProvider.System);
        await A1.DrainAsync();
        await A1.SyncedAsync("metric_pins", pinId);
        // The test relies on A2's pin reaching the server after A1's. If A2 uploaded while disconnected, say so
        // here, rather than as a convergence timeout further down.
        Assert.True(await A2.PendingAsync() > 0, $"A2 uploaded its pin while disconnected: {await DescribeAsync(A2, profile)}");

        await A2.ConnectAsync();
        await A2.DrainAsync();
        Assert.True((await FailedAsync(A2, pinId)).Count == 0, await DescribeAsync(A2, profile));
        foreach (var device in new[] { A1, A2 })
        {
            try
            {
                await Wait.ForAsync(() => MetricPins.ListAsync(device.Db, profile), pins => pins is [{ Target: "estimate", MeasurementId: null }]);
            }
            catch (TimeoutException)
            {
                Assert.Fail($"{(device == A1 ? "A1" : "A2")}: {await DescribeAsync(device, profile)}");
            }
        }

        Assert.Empty(await FailedAsync(A1, pinId));

        // Deleting the pinned value keeps the pin on every device, so the app can say the choice is gone.
        await MetricPins.PinMeasurementAsync(A1.Db, profile, measured, TimeProvider.System);
        await A1.DrainAsync();
        await Wait.ForAsync(() => MetricPins.ListAsync(A2.Db, profile), pins => pins is [{ Target: "measurement" }]);
        await Measurements.DeleteAsync(A1.Db, profile, measured);
        await A1.DrainAsync();
        await Wait.ForAsync(() => IdsAsync(A2, "SELECT id AS Id FROM measurements WHERE id = ?", measured), ids => ids.Length == 0);
        var kept = Assert.Single(await MetricPins.ListAsync(A2.Db, profile));
        Assert.Equal(("measurement", measured), (kept.Target, kept.MeasurementId));

        // B's own write coming back means B's stream has caught up past A's; Alex's pin never arrived.
        var marker = await B.AddWeightAsync(70);
        await B.SyncedAsync("measurements", marker);
        Assert.Empty(await IdsAsync(B, "SELECT id AS Id FROM metric_pins"));
        Assert.Empty(await IdsAsync(B, "SELECT row_id AS Id FROM ps_oplog WHERE row_id = ?", pinId));

        // Unpinning reaches the other device too, and leaves Alex's profile as other tests expect it.
        await MetricPins.UnpinAsync(A1.Db, profile, "max_hr");
        await A1.DrainAsync();
        await Wait.ForAsync(() => MetricPins.ListAsync(A2.Db, profile), pins => pins.Count == 0);
        Assert.Empty(await FailedAsync(A1, pinId));
    }

    [Fact]
    public async Task FavoritesAndWaterReachTheOwnersDevicesOnlyAndAFavoriteCanBeRemovedAndAddedAgain()
    {
        var profile = fx.Alex.ProfileId;
        var household = (await IdsAsync(A1, "SELECT household_id AS Id FROM household_members WHERE profile_id = ?", profile)).First();
        var food = await FoodLibrary.AddAsync(A1.Db, household, new FoodInput("Sync test oats", null, FoodBasis.Mass, 100, 380, 13, 60, 7, []), TimeProvider.System);
        await A1.DrainAsync();
        await A2.SyncedAsync("foods", food);
        var favorite = FoodFavorite.IdForFood(Guid.Parse(profile), Guid.Parse(food)).ToString("D");

        // Both devices mark the food while A2 is offline: the ids are the same, so A2's upload is an upsert, not a second row.
        await A2.DrainAsync();
        await A2.DisconnectAsync();
        await FoodFavorites.SetFoodAsync(A2.Db, profile, food, true, TimeProvider.System);
        await FoodFavorites.SetFoodAsync(A1.Db, profile, food, true, TimeProvider.System);
        var day = new DateOnly(2026, 10, 2);
        var water = await WaterLog.AddAsync(A1.Db, profile, day, 8, "fl_oz", TimeProvider.System);
        await A1.DrainAsync();
        await A2.ConnectAsync();
        await A2.DrainAsync();
        await A1.SyncedAsync("food_favorites", favorite);
        await A2.SyncedAsync("food_favorites", favorite);
        await A2.SyncedAsync("water_entries", water);
        Assert.Empty(await FailedAsync(A1, favorite));
        Assert.Empty(await FailedAsync(A2, favorite));
        Assert.Empty(await FailedAsync(A1, water));
        // SyncedAsync sees a row as downloaded; it shows in its table a moment later.
        await Wait.ForAsync(() => WaterLog.DayAsync(A2.Db, profile, day), rows => rows.Count == 1);
        var entry = Assert.Single(await WaterLog.DayAsync(A2.Db, profile, day));
        Assert.Equal((8.0, "fl_oz", 8 * 29.5735295625), (entry.Volume, entry.VolumeUnit, entry.VolumeMl));

        // Each device sets a water target while A2 is offline: one row, and the last upload wins on both.
        var target = WaterTargetStore.IdFor(profile);
        await A2.DisconnectAsync();
        await WaterTargetStore.SaveAsync(A2.Db, profile, 64, "fl_oz", TimeProvider.System);
        await WaterTargetStore.SaveAsync(A1.Db, profile, 2, "l", TimeProvider.System);
        await A1.DrainAsync();
        await A2.ConnectAsync();
        await A2.DrainAsync();
        foreach (var device in new[] { A1, A2 })
        {
            await Wait.ForAsync(() => WaterTargetStore.GetAsync(device.Db, profile), t => t is { Volume: 64, VolumeUnit: "fl_oz" });
            Assert.Empty(await FailedAsync(device, target));
        }

        // Removed on one device it goes from the other, and its derived id can be used again.
        await FoodFavorites.SetFoodAsync(A2.Db, profile, food, false, TimeProvider.System);
        await A2.DrainAsync();
        await Wait.ForAsync(() => FoodFavorites.FoodsAsync(A1.Db, profile), foods => foods.Count == 0);
        await FoodFavorites.SetFoodAsync(A1.Db, profile, food, true, TimeProvider.System);
        await A1.DrainAsync();
        await Wait.ForAsync(() => FoodFavorites.FoodsAsync(A2.Db, profile), foods => foods.Count == 1);

        // B's own write coming back means B's stream has caught up past Alex's rows; none of them arrived.
        var marker = await B.AddWeightAsync(70);
        await B.SyncedAsync("measurements", marker);
        Assert.Empty(await IdsAsync(B, "SELECT id AS Id FROM food_favorites"));
        Assert.Empty(await IdsAsync(B, "SELECT id AS Id FROM water_entries"));
        Assert.Empty(await IdsAsync(B, "SELECT id AS Id FROM water_targets"));
        Assert.Empty(await IdsAsync(B, "SELECT row_id AS Id FROM ps_oplog WHERE row_id IN (?, ?, ?)", favorite, water, target));
    }

    [Fact]
    public async Task AnOfflineEditToAValueAnotherDeviceDeletedIsQuarantinedNotLost()
    {
        var id = await A1.AddWeightAsync(82);
        await A2.SyncedAsync("measurements", id);

        await A1.DisconnectAsync();
        await A1.Db.Execute("UPDATE measurements SET value = 82.5 WHERE id = ?", [id]);
        await A2.Db.Execute("DELETE FROM measurements WHERE id = ?", [id]);
        await A2.DrainAsync();

        await A1.ConnectAsync();
        await A1.DrainAsync();
        var failed = Assert.Single(await FailedAsync(A1, id));
        Assert.Equal(("PATCH", PostgrestWriter.NoRow), (failed.Op, failed.ErrorCode));
        // The server's state wins: the value is gone here too.
        await Wait.ForAsync(async () => await IdsAsync(A1, "SELECT id AS Id FROM measurements WHERE id = ?", id), ids => ids.Length == 0);

        // Retrying sends the saved edit again; the value is still gone, so it stays quarantined.
        Assert.Equal(RetryResult.Rejected, await Uploads.RetryFailedUploadAsync(A1.Db, failed.Id, A1.Writer, TimeProvider.System, TestContext.Current.CancellationToken));
        Assert.Single(await FailedAsync(A1, id));
    }

    // ADR 0006. A1's upload of a new weigh-in reaches the server, but A1 never hears back, so the write is still in its
    // queue. A2 receives the weigh-in and deletes it. When A1 retries, its upsert of the same id used to put the deleted
    // row back on every device; now the server skips it, and the row stays deleted everywhere.
    [Fact]
    public async Task ARetriedInsertDoesNotBringBackARowAnotherDeviceDeleted()
    {
        await A1.DrainAsync();
        await A1.DisconnectAsync();
        var id = await A1.AddWeightAsync(83);
        var queued = await A1.Db.Get("SELECT data FROM ps_crud WHERE json_extract(data, '$.id') = ?", [id], row => row.GetString("data"));
        var data = (JsonObject)JsonNode.Parse(queued)!["data"]!;
        // The first attempt, whose answer was lost: it went out exactly as Uploads would send it.
        await A1.Writer.PutAsync("measurements", id, Uploads.ToServerRow("measurements", data), TestContext.Current.CancellationToken);
        Assert.Equal(1, await A1.PendingAsync());

        await A2.SyncedAsync("measurements", id);
        await A2.Db.Execute("DELETE FROM measurements WHERE id = ?", [id]);
        await A2.DrainAsync();
        Assert.Empty(await FailedAsync(A2, id));

        await A1.ConnectAsync();
        await A1.DrainAsync();
        // Accepted, not quarantined: there is nothing for the user to retry or discard.
        Assert.Empty(await FailedAsync(A1, id));
        // The server's state wins on A1 too.
        await Wait.ForAsync(async () => await IdsAsync(A1, "SELECT id AS Id FROM measurements WHERE id = ?", id), ids => ids.Length == 0);

        // A marker written after the retry coming back to A2 means A2 has caught up past it: the weigh-in stayed deleted.
        var marker = await A1.AddWeightAsync(84);
        await A1.DrainAsync();
        await A2.SyncedAsync("measurements", marker);
        Assert.Empty(await IdsAsync(A2, "SELECT id AS Id FROM measurements WHERE id = ?", id));
        Assert.Empty(await IdsAsync(A1, "SELECT id AS Id FROM measurements WHERE id = ?", id));
    }

    [Fact]
    public async Task ADeleteRlsSilentlyBlocksIsQuarantinedNotReportedAsDone()
    {
        // Consents keep their history: users may insert them, never delete them.
        var id = Guid.CreateVersion7().ToString();
        await B.Db.Execute(
            "INSERT INTO consents (id, profile_id, kind, version, granted, decided_at) VALUES (?, ?, 'tos', '1', 1, ?)",
            [id, fx.Blake.ProfileId, DateTimeOffset.UtcNow.ToString("O")]);
        await B.DrainAsync();
        await B.SyncedAsync("consents", id);

        await B.Db.Execute("DELETE FROM consents WHERE id = ?", [id]);
        await B.DrainAsync();

        var failed = Assert.Single(await FailedAsync(B, id));
        Assert.Equal(("DELETE", PostgrestWriter.Denied), (failed.Op, failed.ErrorCode));
        // The server still has it, so sync puts it back.
        await Wait.ForAsync(async () => await IdsAsync(B, "SELECT id AS Id FROM consents WHERE id = ?", id), ids => ids.Length == 1);
    }

    [Fact]
    public async Task AForgedWriteIsQuarantinedWithoutBlockingTheQueue()
    {
        // B writes into A's profile: RLS rejects it (42501), so it is parked in failed_uploads, and B's
        // next, valid write still goes through.
        var forged = await B.AddWeightAsync(99, fx.Alex.ProfileId);
        var after = await B.AddWeightAsync(71);
        await B.DrainAsync();

        var failed = Assert.Single(await FailedAsync(B, forged));
        Assert.Equal(("PUT", "42501"), (failed.Op, failed.ErrorCode));
        // The connector logs the table and code only: no ids, no row data.
        var logged = Assert.Single(B.Log.Messages, m => m.Contains("42501", StringComparison.Ordinal) && m.Contains("measurements", StringComparison.Ordinal));
        Assert.DoesNotContain(forged, logged, StringComparison.Ordinal);
        Assert.DoesNotContain(fx.Alex.ProfileId, logged, StringComparison.Ordinal);
        Assert.DoesNotContain("99", logged, StringComparison.Ordinal);

        // The server's state wins: the forged row disappears locally, the valid one stays.
        await B.SyncedAsync("measurements", after);
        await Wait.ForAsync(B.MeasurementsAsync, rows => rows.All(r => r.Id != forged));
        Assert.Contains(await B.MeasurementsAsync(), r => r.Id == after);
        // Nor did it reach A: by the time A's next write is back on A's devices, it would be there too.
        var marker = await A1.AddWeightAsync(80);
        await A2.SyncedAsync("measurements", marker);
        Assert.DoesNotContain(await A2.MeasurementsAsync(), r => r.Id == forged);
    }

    [Fact]
    public async Task AnotherUserSigningInNeverInheritsTheFirstUsersRowsOrUnsentWrites()
    {
        // A third install, used by Alex, then by Blake without a sign-out in between (Alex's session
        // expired while the app was closed, say).
        await using var shared = Device.Create(fx.Backend, fx.Alex);
        await shared.ConnectAsync();
        await shared.DisconnectAsync();
        var unsent = await shared.AddWeightAsync(83);
        Assert.Equal(1, await shared.PendingAsync());

        shared.SignInAs(fx.Blake);
        await shared.ConnectAsync();

        Assert.Equal(0, await shared.PendingAsync());
        Assert.Equal(0, await Uploads.FailedUploadCountAsync(shared.Db));
        Assert.Equal([fx.Blake.ProfileId], await IdsAsync(shared, "SELECT id AS Id FROM profiles"));
        Assert.All(await shared.MeasurementsAsync(), r => Assert.Equal(fx.Blake.ProfileId, r.ProfileId));

        // Alex's weigh-in never reached the server: by the time Alex's next write reaches Alex's other
        // device, the unsent one would have too.
        var marker = await A1.AddWeightAsync(80);
        await A2.SyncedAsync("measurements", marker);
        Assert.DoesNotContain(await A2.MeasurementsAsync(), r => r.Id == unsent);
    }

    private static async Task<string[]> IdsAsync(Device device, string sql, params object[] args) =>
        [.. (await device.Db.GetAll<Device.Row>(sql, args)).Select(r => r.Id)];

    /// <summary>What a device holds of a profile's pins and its quarantined writes, for a failure message.</summary>
    private static async Task<string> DescribeAsync(Device device, string profileId)
    {
        var pins = await MetricPins.ListAsync(device.Db, profileId);
        var status = device.Db.CurrentStatus;
        var state = $"connected {status.Connected}, connecting {status.Connecting}, pending {await device.PendingAsync()}; ";
        var failed = await device.Db.GetAll<FailedDetail>(
            "SELECT table_name AS TableName, op AS Op, error_code AS ErrorCode, error_message AS ErrorMessage FROM failed_uploads");
        return state + "pins [" + string.Join(", ", pins.Select(p => $"{p.MetricCode} {p.Target} {p.MeasurementId ?? "null"}")) + "]; failed [" +
            string.Join(", ", failed.Select(f => $"{f.Op} {f.TableName} {f.ErrorCode}: {f.ErrorMessage}")) + "]";
    }

    private static async Task<List<FailedRow>> FailedAsync(Device device, string rowId) =>
        await device.Db.GetAll<FailedRow>(
            "SELECT id AS Id, op AS Op, error_code AS ErrorCode FROM failed_uploads WHERE row_id = ?", [rowId]);

    public sealed class FailedRow : IFromRow<FailedRow>
    {
        public string Id { get; set; } = "";

        public string Op { get; set; } = "";

        public string? ErrorCode { get; set; }

        public static FailedRow FromRow(IQueryRow row) => new()
        {
            Id = row.GetStringOr("Id", ""),
            Op = row.GetStringOr("Op", ""),
            ErrorCode = row.GetStringOrNull("ErrorCode"),
        };
    }

    public sealed class FailedDetail : IFromRow<FailedDetail>
    {
        public string TableName { get; set; } = "";

        public string Op { get; set; } = "";

        public string? ErrorCode { get; set; }

        public string? ErrorMessage { get; set; }

        public static FailedDetail FromRow(IQueryRow row) => new()
        {
            TableName = row.GetStringOr("TableName", ""),
            Op = row.GetStringOr("Op", ""),
            ErrorCode = row.GetStringOrNull("ErrorCode"),
            ErrorMessage = row.GetStringOrNull("ErrorMessage"),
        };
    }

    public sealed class MeasurementRow : IFromRow<MeasurementRow>
    {
        public double Value { get; set; }

        public string Unit { get; set; } = "";

        public double ValueCanonical { get; set; }

        public string Category { get; set; } = "";

        public string? GroupId { get; set; }

        public static MeasurementRow FromRow(IQueryRow row) => new()
        {
            Value = row.GetDoubleOrZero("Value"),
            Unit = row.GetStringOr("Unit", ""),
            ValueCanonical = row.GetDoubleOrZero("ValueCanonical"),
            Category = row.GetStringOr("Category", ""),
            GroupId = row.GetStringOrNull("GroupId"),
        };
    }

    public sealed class ZoneRow : IFromRow<ZoneRow>
    {
        public string? BoundariesCanonical { get; set; }

        public static ZoneRow FromRow(IQueryRow row) => new()
        {
            BoundariesCanonical = row.GetStringOrNull("BoundariesCanonical"),
        };
    }

    public sealed class SettingsRow : IFromRow<SettingsRow>
    {
        public string? UnitPrefs { get; set; }

        public long Flag { get; set; }

        public static SettingsRow FromRow(IQueryRow row) => new()
        {
            UnitPrefs = row.GetStringOrNull("UnitPrefs"),
            Flag = row.GetLongOrZero("Flag"),
        };
    }

    public sealed class ProfileRow : IFromRow<ProfileRow>
    {
        public string? UnitPrefs { get; set; }

        public double? HeightCm { get; set; }

        public static ProfileRow FromRow(IQueryRow row) => new()
        {
            UnitPrefs = row.GetStringOrNull("UnitPrefs"),
            HeightCm = row.GetDoubleOrNull("HeightCm"),
        };
    }
}
