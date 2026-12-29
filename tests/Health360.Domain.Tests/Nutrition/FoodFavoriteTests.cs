using Health360.Domain.Nutrition;

namespace Health360.Domain.Tests.Nutrition;

public class FoodFavoriteTests
{
    private static readonly Guid Profile = Guid.Parse("0190a0b0-0000-7000-8000-000000000001");
    private static readonly Guid Target = Guid.Parse("0190a0b0-0000-7000-8000-0000000000f1");

    [Fact]
    public void Ids_are_derived_as_the_server_derives_them()
    {
        // The golden values supabase/tests/database/16_food_favorites_water.test.sql checks private.food_favorite_id against.
        Assert.Equal(Guid.Parse("1effd791-fc6b-81f2-a6d4-4c9edbd0725c"), FoodFavorite.IdForFood(Profile, Target));
        Assert.Equal(Guid.Parse("20280b68-fd1c-8160-9c3c-8714f81ce0d8"), FoodFavorite.IdForRecipe(Profile, Target));
        Assert.Equal(Guid.Parse("a896b854-8d94-8b78-aa83-2d7678ef4e56"), FoodFavorite.IdForSavedMeal(Profile, Target));
    }
}
