using Health360.LocalDb.Tests.Support;

namespace Health360.LocalDb.Tests;

/// <summary>Consent decisions in the local database: appended, never edited; the latest one counts; uploaded as inserts.</summary>
public sealed class ConsentsTests
{
    private const string Profile = "0190a0b0-0000-7000-8000-000000000001";
    private const string Other = "0190a0b0-0000-7000-8000-000000000002";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task No_decision_is_null_and_the_latest_decision_counts()
    {
        await using var t = await TestDatabase.OpenAsync();
        var clock = new FixedClock(new DateTimeOffset(2026, 12, 5, 9, 0, 0, TimeSpan.Zero));
        Assert.Null(await Consents.LatestAsync(t.Db, Profile, Consents.PhotoAi));

        await Consents.RecordAsync(t.Db, Profile, Consents.PhotoAi, "v1", true, clock);
        var granted = await Consents.LatestAsync(t.Db, Profile, Consents.PhotoAi);
        Assert.Equal((Consents.PhotoAi, "v1", 1L, "2026-12-05T09:00:00.000Z"), (granted!.Kind, granted.Version, granted.Granted, granted.DecidedAt));

        await Consents.RecordAsync(t.Db, Profile, Consents.PhotoAi, "v1", false, new FixedClock(clock.GetUtcNow().AddMinutes(1)));
        Assert.Equal(0, (await Consents.LatestAsync(t.Db, Profile, Consents.PhotoAi))!.Granted);

        // Two rows: the history is kept.
        Assert.Equal(2, (await t.Db.GetAll<ConsentRow>("SELECT id AS Id FROM consents")).Length);
    }

    [Fact]
    public async Task A_decision_made_in_the_same_millisecond_or_after_the_clock_went_back_still_counts()
    {
        await using var t = await TestDatabase.OpenAsync();
        var clock = new FixedClock(new DateTimeOffset(2026, 12, 5, 9, 0, 0, TimeSpan.Zero));
        await Consents.RecordAsync(t.Db, Profile, Consents.PhotoAi, "v1", true, clock);
        await Consents.RecordAsync(t.Db, Profile, Consents.PhotoAi, "v1", false, clock);
        var withdrawn = await Consents.LatestAsync(t.Db, Profile, Consents.PhotoAi);
        Assert.Equal((0L, "2026-12-05T09:00:00.001Z"), (withdrawn!.Granted, withdrawn.DecidedAt));

        // Synced from the server in Postgres' text form, an hour ahead of this device's clock.
        await t.Db.Execute(
            "INSERT INTO consents (id, profile_id, kind, version, granted, decided_at) VALUES ('00000000-0000-7000-8000-000000000000', ?, ?, 'v1', 0, ?)",
            [Profile, Consents.PhotoAi, "2026-12-05 10:00:00+00"]);
        await Consents.RecordAsync(t.Db, Profile, Consents.PhotoAi, "v1", true, clock);
        var granted = await Consents.LatestAsync(t.Db, Profile, Consents.PhotoAi);
        Assert.Equal((1L, "2026-12-05T10:00:00.001Z"), (granted!.Granted, granted.DecidedAt));
    }

    [Fact]
    public async Task A_decision_later_by_less_than_a_millisecond_still_counts()
    {
        await using var t = await TestDatabase.OpenAsync();
        var clock = new FixedClock(new DateTimeOffset(2026, 12, 5, 9, 0, 0, TimeSpan.Zero));
        await Consents.RecordAsync(t.Db, Profile, Consents.PhotoAi, "v1", true, clock);
        await Consents.RecordAsync(t.Db, Profile, Consents.PhotoAi, "v1", false, new FixedClock(clock.GetUtcNow().AddTicks(4_000)));

        var withdrawn = await Consents.LatestAsync(t.Db, Profile, Consents.PhotoAi);
        Assert.Equal((0L, "2026-12-05T09:00:00.001Z"), (withdrawn!.Granted, withdrawn.DecidedAt));
    }

    [Fact]
    public async Task Only_the_profiles_own_decision_on_that_kind_counts()
    {
        await using var t = await TestDatabase.OpenAsync();
        var clock = new FixedClock(new DateTimeOffset(2026, 12, 5, 9, 0, 0, TimeSpan.Zero));
        await Consents.RecordAsync(t.Db, Other, Consents.PhotoAi, "v1", true, clock);
        await Consents.RecordAsync(t.Db, Profile, "ai_processing", "v1", true, clock);

        Assert.Null(await Consents.LatestAsync(t.Db, Profile, Consents.PhotoAi));
    }

    [Fact]
    public async Task A_later_decision_synced_from_another_device_outranks_an_earlier_one_made_here()
    {
        await using var t = await TestDatabase.OpenAsync();
        await Consents.RecordAsync(t.Db, Profile, Consents.PhotoAi, "v1", true, new FixedClock(new DateTimeOffset(2026, 12, 5, 9, 0, 0, TimeSpan.Zero)));
        await t.Db.Execute(
            "INSERT INTO consents (id, profile_id, kind, version, granted, decided_at) VALUES ('00000000-0000-7000-8000-000000000000', ?, ?, 'v1', 0, ?)",
            [Profile, Consents.PhotoAi, "2026-12-05 10:00:00+00"]);

        Assert.Equal(0, (await Consents.LatestAsync(t.Db, Profile, Consents.PhotoAi))!.Granted);
    }

    [Fact]
    public async Task A_decision_uploads_as_an_insert_without_a_created_at_for_the_server_to_set()
    {
        await using var t = await TestDatabase.OpenAsync();
        var clock = new FixedClock(new DateTimeOffset(2026, 12, 5, 9, 0, 0, TimeSpan.Zero));
        var id = await Consents.RecordAsync(t.Db, Profile, Consents.PhotoAi, "v1", true, clock);
        var writer = new FakeWriter();

        await Uploads.UploadPendingAsync(t.Db, writer, clock, cancellationToken: Ct);

        var write = Assert.Single(writer.Writes);
        Assert.Equal(("PUT", "consents", id), (write.Op, write.Table, write.Id));
        Assert.True(write.Data!["granted"]!.GetValue<bool>());
        Assert.Equal("2026-12-05T09:00:00.000Z", write.Data["decided_at"]!.GetValue<string>());
        Assert.False(write.Data.ContainsKey("created_at"));
    }
}
