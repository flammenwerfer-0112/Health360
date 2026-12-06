using System.Text.Json;
using Health360.Domain.Nutrition;
using Npgsql;
using NpgsqlTypes;

namespace Health360.Importers;

/// <summary>What an Open Food Facts import did. <paramref name="BasisChanged"/> products were left as they were (see <see cref="OpenFoodFactsImporter"/>).</summary>
public sealed record OpenFoodFactsImportResult(int Inserted, int Updated, int Unchanged, int BasisChanged);

/// <summary>
/// Writes Open Food Facts catalogue foods (<c>household_id</c> null, source <c>open_food_facts</c>) in the caller's
/// transaction, keyed by the product's code: inserts new ones, updates changed ones and leaves identical rows
/// untouched. A food's basis can't change (<c>private.foods_fixed</c>), so a product whose basis now reads
/// differently is left as it was and counted, rather than failing the import. Products gone from the export are
/// kept: households' copies record where their values came from. Records the export's version and the attribution
/// notice in <c>reference_datasets</c>. The foods are read as they come, in batches, so an export of millions never
/// sits in memory.
/// </summary>
public static class OpenFoodFactsImporter
{
    private const int BatchSize = 500;

    private const string UpsertSql =
        """
        with existing as (
          select f.basis from public.foods f where f.source = 'open_food_facts' and f.external_id = @external_id
        ), upsert as (
          insert into public.foods (source, external_id, barcode, name, brand, basis, energy_100, protein_100, carbohydrate_100, fat_100, nutrients_100, portions)
          select 'open_food_facts', @external_id, @barcode, @name, @brand, @basis, @energy_100, @protein_100, @carbohydrate_100, @fat_100, @nutrients_100, @portions
          where not exists (select 1 from existing e where e.basis <> @basis)
          on conflict (source, external_id) do update set
            barcode = excluded.barcode,
            name = excluded.name,
            brand = excluded.brand,
            energy_100 = excluded.energy_100,
            protein_100 = excluded.protein_100,
            carbohydrate_100 = excluded.carbohydrate_100,
            fat_100 = excluded.fat_100,
            nutrients_100 = excluded.nutrients_100,
            portions = excluded.portions
          where (foods.barcode, foods.name, foods.brand, foods.energy_100, foods.protein_100, foods.carbohydrate_100, foods.fat_100, foods.nutrients_100, foods.portions)
            is distinct from
            (excluded.barcode, excluded.name, excluded.brand, excluded.energy_100, excluded.protein_100, excluded.carbohydrate_100, excluded.fat_100, excluded.nutrients_100, excluded.portions)
            -- A concurrent import can insert the product after this one read "existing": its row is updated only if
            -- the basis agrees, so values per 100 ml never land on a row per 100 g.
            and foods.basis = excluded.basis
          returning (xmax = 0) as inserted
        )
        select (select u.inserted from upsert u), exists (select 1 from existing e where e.basis <> @basis)
        """;

    private const string DatasetSql =
        """
        insert into public.reference_datasets (code, version, attribution, imported_at)
        values (@code, @version, @attribution, now())
        on conflict (code) do update set version = excluded.version, attribution = excluded.attribution, imported_at = now()
        """;

    public static async Task<OpenFoodFactsImportResult> ImportAsync(
        NpgsqlTransaction tx,
        IEnumerable<OpenFoodFactsFood> foods,
        string version,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(tx);
        ArgumentNullException.ThrowIfNull(foods);
        ArgumentException.ThrowIfNullOrWhiteSpace(version);

        var connection = tx.Connection ?? throw new ArgumentException("The transaction has ended.", nameof(tx));
        int inserted = 0, updated = 0, unchanged = 0, basisChanged = 0;
        foreach (var chunk in foods.Chunk(BatchSize))
        {
            await using var batch = new NpgsqlBatch(connection, tx);
            foreach (var food in chunk)
            {
                batch.BatchCommands.Add(Upsert(food));
            }

            // Products left untouched although nothing read beforehand differed: identical, or inserted meanwhile by a
            // concurrent import with the other basis, which only a later statement can see.
            var untouched = new List<OpenFoodFactsFood>();
            await using (var reader = await batch.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false))
            {
                var index = 0;
                do
                {
                    if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                    {
                        index++;
                        continue;
                    }

                    if (reader.GetBoolean(1))
                    {
                        basisChanged++;
                    }
                    else if (reader.IsDBNull(0))
                    {
                        untouched.Add(chunk[index]);
                    }
                    else if (reader.GetBoolean(0))
                    {
                        inserted++;
                    }
                    else
                    {
                        updated++;
                    }

                    index++;
                }
                while (await reader.NextResultAsync(cancellationToken).ConfigureAwait(false));
            }

            var raced = untouched.Count == 0 ? 0 : await CountOtherBasisAsync(connection, tx, untouched, cancellationToken).ConfigureAwait(false);
            basisChanged += raced;
            unchanged += untouched.Count - raced;
        }

        await using (var command = new NpgsqlCommand(DatasetSql, connection, tx))
        {
            command.Parameters.AddWithValue("code", OpenFoodFacts.DatasetCode);
            command.Parameters.AddWithValue("version", version);
            command.Parameters.AddWithValue("attribution", OpenFoodFacts.Attribution);
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        return new OpenFoodFactsImportResult(inserted, updated, unchanged, basisChanged);
    }

    private static async Task<int> CountOtherBasisAsync(
        NpgsqlConnection connection, NpgsqlTransaction tx, List<OpenFoodFactsFood> foods, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(
            """
            select count(*)::int from unnest(@external_ids, @bases) as u(external_id, basis)
            join public.foods f on f.source = 'open_food_facts' and f.external_id = u.external_id and f.basis <> u.basis
            """, connection, tx);
        command.Parameters.AddWithValue("external_ids", NpgsqlDbType.Array | NpgsqlDbType.Text, foods.Select(f => f.ExternalId).ToArray());
        command.Parameters.AddWithValue("bases", NpgsqlDbType.Array | NpgsqlDbType.Text, foods.Select(Basis).ToArray());
        return (int)(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false))!;
    }

    private static string Basis(OpenFoodFactsFood food) => food.Basis == FoodBasis.Volume ? "ml" : "g";

    private static NpgsqlBatchCommand Upsert(OpenFoodFactsFood food)
    {
        var command = new NpgsqlBatchCommand(UpsertSql);
        command.Parameters.AddWithValue("external_id", food.ExternalId);
        command.Parameters.AddWithValue("barcode", food.Barcode);
        command.Parameters.AddWithValue("name", food.Name);
        command.Parameters.Add(new NpgsqlParameter("brand", NpgsqlDbType.Text) { Value = (object?)food.Brand ?? DBNull.Value });
        command.Parameters.AddWithValue("basis", NpgsqlDbType.Text, Basis(food));
        AddNumber(command, "energy_100", food.Energy100);
        AddNumber(command, "protein_100", food.Protein100);
        AddNumber(command, "carbohydrate_100", food.Carbohydrate100);
        AddNumber(command, "fat_100", food.Fat100);
        command.Parameters.AddWithValue("nutrients_100", NpgsqlDbType.Jsonb, JsonSerializer.Serialize(food.Nutrients100));
        object portions = food.Serving is { } serving ? new[] { new { name = OpenFoodFacts.ServingPortionName, amount = serving } } : Array.Empty<object>();
        command.Parameters.AddWithValue("portions", NpgsqlDbType.Jsonb, JsonSerializer.Serialize(portions));
        return command;
    }

    private static void AddNumber(NpgsqlBatchCommand command, string name, double? value) =>
        command.Parameters.Add(new NpgsqlParameter(name, NpgsqlDbType.Double) { Value = value is { } v ? v : DBNull.Value });
}
