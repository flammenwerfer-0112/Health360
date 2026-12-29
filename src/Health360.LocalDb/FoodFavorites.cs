using Health360.Domain.Nutrition;
using PowerSync.Common.Client;

namespace Health360.LocalDb;

/// <summary>
/// The profile's favorite foods and recipes (<c>food_favorites</c>, U) in the local database. A favorite only points at
/// a household food or recipe, so it is listed while that is on this device, with its current name and values; one
/// whose food was deleted, or left with a household, isn't listed. The row id is derived from the profile and the food
/// or recipe (<see cref="FoodFavorite"/>), so a favorite set on two offline devices ends as one row.
/// </summary>
public static class FoodFavorites
{
    /// <summary>The profile's favorite foods on this device, by name.</summary>
    public static Task<List<FoodRow>> FoodsAsync(IPowerSyncDatabase db, string profileId)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentException.ThrowIfNullOrEmpty(profileId);
        return db.GetAll<FoodRow>(
            $"SELECT {FoodLibrary.Columns} FROM foods f WHERE f.household_id IS NOT NULL " +
            "AND f.id IN (SELECT food_id FROM food_favorites WHERE profile_id = ? AND food_id IS NOT NULL) ORDER BY f.name COLLATE NOCASE, f.id",
            [profileId]);
    }

    /// <summary>The profile's favorite recipes on this device, by name.</summary>
    public static Task<List<RecipeRow>> RecipesAsync(IPowerSyncDatabase db, string profileId)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentException.ThrowIfNullOrEmpty(profileId);
        return db.GetAll<RecipeRow>(
            $"SELECT {Recipes.RecipeColumns} FROM recipes r " +
            "WHERE r.id IN (SELECT recipe_id FROM food_favorites WHERE profile_id = ? AND recipe_id IS NOT NULL) ORDER BY r.name COLLATE NOCASE, r.id",
            [profileId]);
    }

    /// <summary>Marks a household food as a favorite of the profile's, or removes the mark. Setting what is already so changes nothing.</summary>
    /// <exception cref="InvalidOperationException">The food to mark is no longer on this device.</exception>
    public static Task SetFoodAsync(IPowerSyncDatabase db, string profileId, string foodId, bool favorite, TimeProvider clock) =>
        SetAsync(db, profileId, FoodFavorite.IdForFood(Guid.Parse(profileId), Guid.Parse(foodId)), "food_id", foodId, favorite, clock,
            "SELECT id AS Id FROM foods WHERE id = ? AND household_id IS NOT NULL", "That food is no longer on this device.");

    /// <summary>Marks a household recipe as a favorite of the profile's, or removes the mark. Setting what is already so changes nothing.</summary>
    /// <exception cref="InvalidOperationException">The recipe to mark is no longer on this device.</exception>
    public static Task SetRecipeAsync(IPowerSyncDatabase db, string profileId, string recipeId, bool favorite, TimeProvider clock) =>
        SetAsync(db, profileId, FoodFavorite.IdForRecipe(Guid.Parse(profileId), Guid.Parse(recipeId)), "recipe_id", recipeId, favorite, clock,
            "SELECT id AS Id FROM recipes WHERE id = ?", "That recipe is no longer on this device.");

    private static Task SetAsync(
        IPowerSyncDatabase db, string profileId, Guid favoriteId, string column, string targetId, bool favorite, TimeProvider clock,
        string targetSql, string missing)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(clock);
        var id = favoriteId.ToString("D");
        return db.WriteTransaction(async tx =>
        {
            var marked = await tx.GetOptional<WorkoutPlans.IdOnly>("SELECT id AS Id FROM food_favorites WHERE id = ?", [id]).ConfigureAwait(false) is not null;
            if (marked == favorite)
            {
                return;
            }

            if (!favorite)
            {
                await tx.Execute("DELETE FROM food_favorites WHERE id = ? AND profile_id = ?", [id, profileId]).ConfigureAwait(false);
                return;
            }

            _ = await tx.GetOptional<WorkoutPlans.IdOnly>(targetSql, [targetId]).ConfigureAwait(false) ?? throw new InvalidOperationException(missing);
            var now = Timestamps.UtcNow(clock);
            await tx.Execute($"INSERT INTO food_favorites (id, profile_id, {column}, created_at, updated_at) VALUES (?, ?, ?, ?, ?)",
                [id, profileId, targetId, now, now]).ConfigureAwait(false);
        });
    }
}
