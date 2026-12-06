using System.Text.Json;
using Health360.Contracts.Nutrition;
using Health360.Domain.Nutrition;
using Health360.Server.Auth;
using Health360.Server.Data;
using Npgsql;

namespace Health360.Server.Foods;

/// <summary>Open Food Facts products imported into the food catalogue (tools/importers, <c>off</c>).</summary>
public interface IOpenFoodFactsCatalogue
{
    /// <summary>The imported product with this 14-digit GTIN, or null when the catalogue has none.</summary>
    Task<BarcodeMatch?> FindAsync(SignedInUser user, string gtin14, CancellationToken cancellationToken);
}

/// <summary>
/// Reads the catalogue as the signed-in user, so the <c>foods_select</c> policy applies as for any read; catalogue
/// rows are readable by everyone signed in and the query asks for nothing else. The importer stores each product's
/// barcode in its 14-digit form, so one exact match finds it whatever form it was scanned in. Two products can share
/// one barcode when Open Food Facts holds the code in two forms (a UPC-A with and without its leading zero) and an
/// older import kept one; the form the live API would be asked for first wins, then the most recently updated row.
/// </summary>
public sealed class OpenFoodFactsCatalogue(IUserDatabase db) : IOpenFoodFactsCatalogue
{
    internal const string Query = """
        select f.external_id, f.name, f.brand, f.basis, f.energy_100, f.protein_100, f.carbohydrate_100, f.fat_100, f.portions::text
        from public.foods f
        where f.household_id is null and f.source = 'open_food_facts' and f.barcode = $1
        order by f.external_id = $2 desc, f.updated_at desc, f.external_id
        limit 1
        """;

    public Task<BarcodeMatch?> FindAsync(SignedInUser user, string gtin14, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(user);
        ArgumentException.ThrowIfNullOrEmpty(gtin14);
        return db.RunAsync(user, async (connection, ct) =>
        {
            await using var command = new NpgsqlCommand(Query, connection);
            command.Parameters.Add(new NpgsqlParameter { Value = gtin14 });
            command.Parameters.Add(new NpgsqlParameter { Value = OpenFoodFactsClient.LookupForms(gtin14).First() });
            await using var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
            if (!await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                return null;
            }

            var basis = reader.GetString(3) == "ml" ? FoodBasis.Volume : FoodBasis.Mass;
            return new BarcodeMatch(
                BarcodeSource.OpenFoodFacts,
                reader.GetString(0),
                gtin14,
                reader.GetString(1),
                reader.IsDBNull(2) ? null : reader.GetString(2),
                basis,
                Number(reader, 4),
                Number(reader, 5),
                Number(reader, 6),
                Number(reader, 7),
                Serving(reader.GetString(8)));
        }, cancellationToken);
    }

    private static double? Number(NpgsqlDataReader reader, int ordinal) => reader.IsDBNull(ordinal) ? null : reader.GetDouble(ordinal);

    /// <summary>The importer's <c>1 serving</c> portion, if the product had a serving size in its basis's unit.</summary>
    private static double? Serving(string portions)
    {
        using var document = JsonDocument.Parse(portions);
        foreach (var portion in document.RootElement.EnumerateArray())
        {
            if (portion.TryGetProperty("name", out var name) && name.ValueKind == JsonValueKind.String && name.ValueEquals("1 serving")
                && portion.TryGetProperty("amount", out var amount) && amount.ValueKind == JsonValueKind.Number)
            {
                return amount.GetDouble();
            }
        }

        return null;
    }
}
