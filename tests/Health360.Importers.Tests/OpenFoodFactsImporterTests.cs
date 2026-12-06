using Health360.Domain.Nutrition;
using Npgsql;

namespace Health360.Importers.Tests;

/// <summary>
/// The Open Food Facts import against a migrated database from <c>HEALTH360_TEST_DATABASE</c>, inside a transaction
/// that is rolled back; skipped without it.
/// </summary>
[Trait("Category", "Database")]
public sealed class OpenFoodFactsImporterTests
{
    private const string EnvironmentVariable = "HEALTH360_TEST_DATABASE";

    private static readonly string? ConnectionString = Environment.GetEnvironmentVariable(EnvironmentVariable);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static List<OpenFoodFactsFood> Sample() => OpenFoodFactsTests.ReadLines(OpenFoodFactsTests.SampleLines, new OpenFoodFactsTally());

    [Fact]
    public async Task Importing_again_creates_no_duplicates_and_leaves_unchanged_rows_alone()
    {
        Assert.SkipUnless(ConnectionString is { Length: > 0 }, $"Set {EnvironmentVariable} to run the database tests.");
        var foods = Sample();
        await using var connection = new NpgsqlConnection(ConnectionString);
        await connection.OpenAsync(Ct);
        await using var tx = await connection.BeginTransactionAsync(Ct);

        // Assumes the sample's codes aren't in the database yet (a disposable test database).
        var first = await OpenFoodFactsImporter.ImportAsync(tx, foods, "2026-12-01", Ct);
        var before = await RowVersions(tx, foods);
        var second = await OpenFoodFactsImporter.ImportAsync(tx, foods, "2026-12-01", Ct);
        var corrected = foods.Select((f, i) => i == 1 ? f with { Name = "Cola, renamed" } : f).ToList();
        var third = await OpenFoodFactsImporter.ImportAsync(tx, corrected, "2026-12-06", Ct);

        Assert.Equal(new OpenFoodFactsImportResult(foods.Count, 0, 0, 0), first);
        Assert.Equal(new OpenFoodFactsImportResult(0, 0, foods.Count, 0), second);
        Assert.Equal(new OpenFoodFactsImportResult(0, 1, foods.Count - 1, 0), third);
        var after = await RowVersions(tx, foods);
        Assert.Equal(before[0], after[0]); // untouched: the same row version
        Assert.NotEqual(before[1], after[1]);

        await using (var check = new NpgsqlCommand(
            """
            select household_id is null, source, barcode, basis, name, brand, energy_100, protein_100, carbohydrate_100, fat_100,
                   nutrients_100::text, portions::text, verified
            from public.foods where source = 'open_food_facts' and external_id = '3017620422003'
            """, connection, tx))
        await using (var reader = await check.ExecuteReaderAsync(Ct))
        {
            Assert.True(await reader.ReadAsync(Ct));
            Assert.True(reader.GetBoolean(0));
            Assert.Equal(("open_food_facts", "03017620422003", "g"), (reader.GetString(1), reader.GetString(2), reader.GetString(3)));
            Assert.Equal(("Nutella hazelnut spread", "Ferrero"), (reader.GetString(4), reader.GetString(5)));
            Assert.Equal((539d, 6.3, 57.5, 30.9), (reader.GetDouble(6), reader.GetDouble(7), reader.GetDouble(8), reader.GetDouble(9)));
            Assert.Equal("""{"sodium": 42.8, "sugars": 56.3, "saturated_fat": 10.6}""", reader.GetString(10));
            Assert.Equal("""[{"name": "1 serving", "amount": 15}]""", reader.GetString(11));
            Assert.False(reader.GetBoolean(12));
        }

        await using (var cola = new NpgsqlCommand(
            "select basis, brand is null, protein_100 is null, portions::text from public.foods where source = 'open_food_facts' and external_id = '5449000000996'",
            connection, tx))
        await using (var reader = await cola.ExecuteReaderAsync(Ct))
        {
            Assert.True(await reader.ReadAsync(Ct));
            Assert.Equal(("ml", true, true), (reader.GetString(0), reader.GetBoolean(1), reader.GetBoolean(2)));
            Assert.Equal("""[{"name": "1 serving", "amount": 330}]""", reader.GetString(3));
        }

        await using var dataset = new NpgsqlCommand(
            "select version, attribution from public.reference_datasets where code = 'open-food-facts'", connection, tx);
        await using (var reader = await dataset.ExecuteReaderAsync(Ct))
        {
            Assert.True(await reader.ReadAsync(Ct));
            Assert.Equal(("2026-12-06", OpenFoodFacts.Attribution), (reader.GetString(0), reader.GetString(1)));
        }

        await tx.RollbackAsync(Ct);
    }

    [Fact]
    public async Task A_product_whose_basis_now_reads_differently_is_kept_as_it_was_and_counted()
    {
        Assert.SkipUnless(ConnectionString is { Length: > 0 }, $"Set {EnvironmentVariable} to run the database tests.");
        var cola = Sample().Single(f => f.ExternalId == "5449000000996");
        await using var connection = new NpgsqlConnection(ConnectionString);
        await connection.OpenAsync(Ct);
        await using var tx = await connection.BeginTransactionAsync(Ct);

        await OpenFoodFactsImporter.ImportAsync(tx, [cola], "1", Ct);
        var result = await OpenFoodFactsImporter.ImportAsync(tx, [cola with { Basis = FoodBasis.Mass, Energy100 = 1 }], "2", Ct);

        Assert.Equal(new OpenFoodFactsImportResult(0, 0, 0, 1), result);
        await using var check = new NpgsqlCommand(
            "select basis, energy_100 from public.foods where source = 'open_food_facts' and external_id = '5449000000996'", connection, tx);
        await using (var reader = await check.ExecuteReaderAsync(Ct))
        {
            Assert.True(await reader.ReadAsync(Ct));
            Assert.Equal(("ml", cola.Energy100), (reader.GetString(0), reader.GetDouble(1)));
        }

        await tx.RollbackAsync(Ct);
    }

    [Fact]
    public async Task A_concurrent_import_reading_another_basis_leaves_the_row_it_waited_for_alone()
    {
        Assert.SkipUnless(ConnectionString is { Length: > 0 }, $"Set {EnvironmentVariable} to run the database tests.");
        // Both imports commit or wait on each other, so this one uses its own code and deletes it afterwards.
        var code = $"race-{Guid.NewGuid():N}";
        var cola = Sample().Single(f => f.ExternalId == "5449000000996") with { ExternalId = code };
        await using var first = new NpgsqlConnection(ConnectionString);
        await using var second = new NpgsqlConnection(ConnectionString);
        await first.OpenAsync(Ct);
        await second.OpenAsync(Ct);
        try
        {
            await using var firstTx = await first.BeginTransactionAsync(Ct);
            await OpenFoodFactsImporter.ImportAsync(firstTx, [cola], "1", Ct);

            // The second import starts before the first commits, so it doesn't see the row, and waits on its insert.
            await using var secondTx = await second.BeginTransactionAsync(Ct);
            var racing = OpenFoodFactsImporter.ImportAsync(secondTx, [cola with { Basis = FoodBasis.Mass, Energy100 = 1 }], "2", Ct);
            await WaitUntilBlockedAsync(second.ProcessID);
            await firstTx.CommitAsync(Ct);
            var result = await racing;
            await secondTx.CommitAsync(Ct);

            // Counted as a basis change, although the import couldn't see the row when it started.
            Assert.Equal(new OpenFoodFactsImportResult(0, 0, 0, 1), result);
            await using var check = new NpgsqlCommand(
                "select basis, energy_100 from public.foods where source = 'open_food_facts' and external_id = @code", first);
            check.Parameters.AddWithValue("code", code);
            await using var reader = await check.ExecuteReaderAsync(Ct);
            Assert.True(await reader.ReadAsync(Ct));
            Assert.Equal(("ml", cola.Energy100), (reader.GetString(0), reader.GetDouble(1)));
        }
        finally
        {
            await using var cleanup = new NpgsqlCommand(
                "delete from public.foods where source = 'open_food_facts' and external_id = @code", first);
            cleanup.Parameters.AddWithValue("code", code);
            await cleanup.ExecuteNonQueryAsync(CancellationToken.None);
        }

        async Task WaitUntilBlockedAsync(int pid)
        {
            await using var probe = new NpgsqlConnection(ConnectionString);
            await probe.OpenAsync(Ct);
            await using var waiting = new NpgsqlCommand("select cardinality(pg_blocking_pids(@pid)) > 0", probe);
            waiting.Parameters.AddWithValue("pid", pid);
            for (var i = 0; i < 200; i++)
            {
                if (await waiting.ExecuteScalarAsync(Ct) is true) return;
                await Task.Delay(25, Ct);
            }

            Assert.Fail("The second import never waited on the first.");
        }
    }

    [Fact]
    public async Task Streams_more_products_than_one_batch()
    {
        Assert.SkipUnless(ConnectionString is { Length: > 0 }, $"Set {EnvironmentVariable} to run the database tests.");
        var template = Sample()[0];
        var read = 0;
        IEnumerable<OpenFoodFactsFood> Products()
        {
            for (var i = 0; i < 1203; i++)
            {
                read++;
                yield return template with { ExternalId = $"test-{i}", Name = $"Product {i}" };
            }
        }

        await using var connection = new NpgsqlConnection(ConnectionString);
        await connection.OpenAsync(Ct);
        await using var tx = await connection.BeginTransactionAsync(Ct);

        var result = await OpenFoodFactsImporter.ImportAsync(tx, Products(), "test", Ct);

        Assert.Equal(1203, read);
        Assert.Equal(new OpenFoodFactsImportResult(1203, 0, 0, 0), result);
        await tx.RollbackAsync(Ct);
    }

    private static async Task<List<string>> RowVersions(NpgsqlTransaction tx, IReadOnlyList<OpenFoodFactsFood> foods)
    {
        var versions = new List<string>();
        foreach (var food in foods)
        {
            await using var command = new NpgsqlCommand(
                "select ctid::text from public.foods where source = 'open_food_facts' and external_id = @id", tx.Connection, tx);
            command.Parameters.AddWithValue("id", food.ExternalId);
            versions.Add((string)(await command.ExecuteScalarAsync(Ct))!);
        }

        return versions;
    }
}
