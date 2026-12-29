using Health360.Domain.Ids;

namespace Health360.Domain.Nutrition;

/// <summary>
/// The row id of a profile's favorite food, recipe or saved meal, the same on every device, so marking one on two offline devices
/// upserts one row. <c>private.food_favorite_id</c> on the server derives and checks the same value.
/// </summary>
public static class FoodFavorite
{
    public static Guid IdForFood(Guid profileId, Guid foodId) =>
        UuidV8.FromName($"health360/food_favorites/{profileId:D}/food/{foodId:D}");

    public static Guid IdForRecipe(Guid profileId, Guid recipeId) =>
        UuidV8.FromName($"health360/food_favorites/{profileId:D}/recipe/{recipeId:D}");

    public static Guid IdForSavedMeal(Guid profileId, Guid savedMealId) =>
        UuidV8.FromName($"health360/food_favorites/{profileId:D}/saved_meal/{savedMealId:D}");
}
