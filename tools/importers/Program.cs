using System.Text.Json;
using Health360.Importers;
using Npgsql;

// Imports reference data into a migrated database.
//
// The exercise library from free-exercise-db:
//
//   curl -fsSLo exercises.json https://raw.githubusercontent.com/yuhonas/free-exercise-db/<commit>/dist/exercises.json
//   HEALTH360_IMPORT_DATABASE='Host=127.0.0.1;Port=54322;Username=postgres;Password=postgres;Database=postgres' \
//     dotnet run --project tools/importers -- exercises exercises.json <commit>
//
// USDA FoodData Central foods, one JSON download at a time (Foundation Foods, SR Legacy, FNDDS survey foods), from
// https://fdc.nal.usda.gov/download-datasets, for example:
//
//   curl -fsSLO https://fdc.nal.usda.gov/fdc-datasets/FoodData_Central_sr_legacy_food_json_2018-04.zip
//   unzip FoodData_Central_sr_legacy_food_json_2018-04.zip
//   HEALTH360_IMPORT_DATABASE='...' \
//     dotnet run --project tools/importers -- foods FoodData_Central_sr_legacy_food_json_2018-04.json 2018-04
//
// Open Food Facts products, from the JSONL export (https://world.openfoodfacts.org/data; ODbL 1.0, see
// docs/calculations.md, Open Food Facts import), read straight from the .gz file. Use the export, never the product
// API, for bulk reads, as Open Food Facts asks. Optionally only the products sold in some countries:
//
//   curl -fsSLO https://static.openfoodfacts.org/data/openfoodfacts-products.jsonl.gz
//   HEALTH360_IMPORT_DATABASE='...' \
//     dotnet run --project tools/importers -c Release -- off openfoodfacts-products.jsonl.gz 2026-12-06 --country en:sweden
//
// The connection needs a role that may write system rows (postgres or service_role). Re-running is safe.

const string Variable = "HEALTH360_IMPORT_DATABASE";
const string Usage =
    """
    Usage:
      exercises <path to free-exercise-db exercises.json> <dataset version, e.g. the commit>
      foods <path to a FoodData Central JSON download> <dataset version, e.g. the release date>
      off <path to the Open Food Facts JSONL export, .gz or plain> <export date> [--country <tag, e.g. en:sweden>]...
    """;

if (args is ["off", var offPath, var offVersion, .. var options] && !string.IsNullOrWhiteSpace(offVersion))
{
    var countries = new HashSet<string>(StringComparer.Ordinal);
    for (var i = 0; i < options.Length; i += 2)
    {
        if (options[i] != "--country" || i + 1 >= options.Length || string.IsNullOrWhiteSpace(options[i + 1]))
        {
            Console.Error.WriteLine(Usage);
            return 2;
        }

        countries.Add(options[i + 1].Trim().ToLowerInvariant());
    }

    return await ImportOpenFoodFactsAsync(offPath, offVersion, new OpenFoodFactsFilter(countries));
}

if (args is not [var kind and ("exercises" or "foods"), var path, var version] || string.IsNullOrWhiteSpace(version))
{
    Console.Error.WriteLine(Usage);
    return 2;
}

var connectionString = Environment.GetEnvironmentVariable(Variable);
if (string.IsNullOrEmpty(connectionString))
{
    Console.Error.WriteLine($"Set {Variable} to an Npgsql connection string for a migrated database.");
    return 2;
}

ParsedDataset? exercises = null;
ParsedFoods? foods = null;
try
{
    await using var file = File.OpenRead(path);
    if (kind == "exercises")
    {
        exercises = FreeExerciseDb.Parse(file);
    }
    else
    {
        foods = FoodDataCentral.Parse(file);
    }
}
catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
{
    Console.Error.WriteLine($"Could not read {path}: {e.Message}");
    return 2;
}

var skipped = exercises?.Skipped ?? foods!.Skipped;
foreach (var entry in skipped)
{
    Console.Error.WriteLine($"Skipped entry {entry.Index} ({entry.ExternalId ?? "no id"}): {entry.Reason}");
}

if ((exercises?.Exercises.Count ?? foods!.Foods.Count) == 0)
{
    Console.Error.WriteLine($"No {kind} to import.");
    return 1;
}

try
{
    await using var connection = new NpgsqlConnection(connectionString);
    await connection.OpenAsync();
    await using var tx = await connection.BeginTransactionAsync();
    string summary;
    if (exercises is not null)
    {
        var result = await ExerciseImporter.ImportAsync(tx, exercises.Exercises, version);
        summary = $"{FreeExerciseDb.DatasetCode} {version}: {Counts(result)}, {skipped.Count} skipped";
    }
    else
    {
        var result = await FoodImporter.ImportAsync(tx, foods!.Dataset, foods.Foods, version);
        summary = $"{foods.Dataset.Code} {version}: {Counts(result)}, {skipped.Count} skipped, {foods.PortionsDropped} portions dropped";
    }

    await tx.CommitAsync();
    Console.WriteLine(summary);
    return 0;
}
catch (NpgsqlException e)
{
    // The message only; the connection string (and its password) is never printed.
    Console.Error.WriteLine($"Import failed: {e.Message}");
    return 1;
}
catch (ArgumentException)
{
    // A malformed connection string. Npgsql's message can quote part of it, so it isn't printed.
    Console.Error.WriteLine($"{Variable} is not a valid Npgsql connection string.");
    return 2;
}

// Streams the export into the database in one transaction: millions of lines are never held in memory, and a
// failure part-way leaves the catalogue as it was.
static async Task<int> ImportOpenFoodFactsAsync(string path, string version, OpenFoodFactsFilter filter)
{
    var connectionString = Environment.GetEnvironmentVariable(Variable);
    if (string.IsNullOrEmpty(connectionString))
    {
        Console.Error.WriteLine($"Set {Variable} to an Npgsql connection string for a migrated database.");
        return 2;
    }

    var tally = new OpenFoodFactsTally();
    try
    {
        await using var file = File.OpenRead(path);
        using var lines = OpenFoodFacts.OpenText(file);
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var tx = await connection.BeginTransactionAsync();
        var result = await OpenFoodFactsImporter.ImportAsync(tx, OpenFoodFacts.Read(lines, filter, tally), version);
        foreach (var (reason, count) in tally.Skipped)
        {
            Console.Error.WriteLine($"Skipped {count} ({reason})");
        }

        if (tally.Kept == 0)
        {
            Console.Error.WriteLine("No products to import.");
            return 1;
        }

        await tx.CommitAsync();
        Console.WriteLine(
            $"{OpenFoodFacts.DatasetCode} {version}: {result.Inserted} added, {result.Updated} updated, {result.Unchanged} unchanged, " +
            $"{result.BasisChanged} kept (basis changed), {tally.SkippedTotal} of {tally.Read} skipped, {tally.NutrientsDropped} nutrient values dropped");
        return 0;
    }
    catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
    {
        Console.Error.WriteLine($"Could not read {path}: {e.Message}");
        return 2;
    }
    catch (NpgsqlException e)
    {
        Console.Error.WriteLine($"Import failed: {e.Message}");
        return 1;
    }
    catch (ArgumentException)
    {
        Console.Error.WriteLine($"{Variable} is not a valid Npgsql connection string.");
        return 2;
    }
}

static string Counts(ImportResult result) => $"{result.Inserted} added, {result.Updated} updated, {result.Unchanged} unchanged";
