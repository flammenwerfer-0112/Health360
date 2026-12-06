using Health360.Contracts.Nutrition;
using Health360.Domain.Nutrition;
using Health360.Server.Auth;
using Health360.Server.Data;
using Health360.Server.Foods;
using Health360.Server.Tests.Support;
using Npgsql;

namespace Health360.Server.Tests;

/// <summary>
/// Imported Open Food Facts products read by barcode against a real migrated database (see
/// <see cref="DatabaseFixture"/>), as the signed-in user so RLS applies.
/// </summary>
[Trait("Category", "Database")]
public sealed class OpenFoodFactsCatalogueTests(DatabaseFixture db) : IClassFixture<DatabaseFixture>, IAsyncLifetime
{
    private static readonly Guid[] Ids =
    [
        Guid.Parse("52000000-0000-0000-0000-000000000001"),
        Guid.Parse("52000000-0000-0000-0000-000000000002"),
        Guid.Parse("52000000-0000-0000-0000-000000000003"),
        Guid.Parse("52000000-0000-0000-0000-000000000004"),
    ];

    private NpgsqlDataSource _api = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string Admin => Environment.GetEnvironmentVariable(DatabaseFixture.EnvironmentVariable)!;

    public async ValueTask InitializeAsync()
    {
        Assert.SkipUnless(db.Available, $"Set {DatabaseFixture.EnvironmentVariable} to run the database tests.");
        _api = NpgsqlDataSource.Create(db.ApiConnectionString);
        await AsAdminAsync("delete from public.foods where id = any($1)");
        await AsAdminAsync(
            """
            insert into public.foods (id, source, external_id, barcode, name, brand, basis, energy_100, protein_100, carbohydrate_100, fat_100, portions, updated_at) values
              ($1[1], 'open_food_facts', '036000291452', '00036000291452', 'Older, 12 digits', null, 'g', 100, null, null, null, '[]', now() + interval '1 day'),
              ($1[2], 'open_food_facts', '0036000291452', '00036000291452', 'Crackers', 'Brand', 'g', 480, 8, 60, 20, '[{"name": "1 serving", "amount": 30}]', now()),
              ($1[3], 'open_food_facts', '5449000000996', '05449000000996', 'Cola', null, 'ml', 42, null, 10.6, null, '[]', now()),
              ($1[4], 'usda_fdc', 'catalogue-off-test', '00000096385074', 'A USDA row with a barcode', null, 'g', 1, null, null, null, '[]', now());
            """);
    }

    public async ValueTask DisposeAsync()
    {
        if (_api is not null)
        {
            await AsAdminAsync("delete from public.foods where id = any($1)");
            await _api.DisposeAsync();
        }
    }

    private OpenFoodFactsCatalogue Catalogue => new(new UserDatabase(_api));

    private static SignedInUser As(TestUser user) => new(user.UserId, $$"""{"sub":"{{user.UserId}}","role":"authenticated"}""");

    [Fact]
    public async Task Finds_an_imported_product_by_its_14_digit_barcode_preferring_the_form_open_food_facts_is_asked_for()
    {
        var match = await Catalogue.FindAsync(As(db.A!), "00036000291452", Ct);

        // Two rows hold this barcode; the 13-digit form wins over the more recently updated 12-digit one.
        Assert.Equal(
            new BarcodeMatch(BarcodeSource.OpenFoodFacts, "0036000291452", "00036000291452", "Crackers", "Brand", FoodBasis.Mass, 480, 8, 60, 20, 30),
            match);
    }

    [Fact]
    public async Task A_volume_product_without_a_serving_comes_back_per_100_ml()
    {
        var match = await Catalogue.FindAsync(As(db.B!), "05449000000996", Ct);

        Assert.Equal(new BarcodeMatch(BarcodeSource.OpenFoodFacts, "5449000000996", "05449000000996", "Cola", null, FoodBasis.Volume, 42, null, 10.6, null, null), match);
    }

    [Fact]
    public async Task Only_open_food_facts_rows_are_answered()
    {
        Assert.Null(await Catalogue.FindAsync(As(db.A!), "00000096385074", Ct));
        Assert.Null(await Catalogue.FindAsync(As(db.A!), "04006381333931", Ct));
    }

    private static async Task AsAdminAsync(string sql)
    {
        await using var connection = new NpgsqlConnection(Admin);
        await connection.OpenAsync(Ct);
        await using var batch = new NpgsqlCommand(sql, connection);
        batch.Parameters.Add(new NpgsqlParameter { Value = Ids });
        await batch.ExecuteNonQueryAsync(Ct);
    }
}
