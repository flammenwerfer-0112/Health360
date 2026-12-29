using Health360.Contracts.Nutrition;
using Health360.Domain.Nutrition;
using Health360.Domain.Units;
using Health360.LocalDb;
using PowerSync.Common.Client;

namespace Health360.UI.Data;

/// <summary>
/// The Food tab's access to the signed-in user's food log and the household's foods in the local database. Every
/// write is local first and uploads when online, so a whole day can be logged offline.
/// </summary>
public sealed class FoodService(PowerSyncDatabase db, ProfileService profiles, ICatalogueSearch catalogue, BarcodeLookup barcodes, TimeProvider clock)
{
    public string? ProfileId => profiles.Profile?.Id;

    /// <summary>Today on this device.</summary>
    public DateOnly Today => DateOnly.FromDateTime(clock.GetLocalNow().DateTime);

    /// <summary>The hour on this device, for the meal a new entry starts in.</summary>
    public int Hour => clock.GetLocalNow().Hour;

    public UnitPrefs UnitPrefs => profiles.UnitPrefs;

    public IAsyncEnumerable<List<FoodLogEntryRow>> WatchDay(DateOnly date, CancellationToken cancellationToken) =>
        FoodLog.WatchDay(db, RequireProfile(), date, cancellationToken);

    /// <summary>The profile's entries from <paramref name="from"/> to <paramref name="to"/>, both included, now and after every change.</summary>
    public IAsyncEnumerable<List<FoodLogEntryRow>> WatchRange(DateOnly from, DateOnly to, CancellationToken cancellationToken) =>
        FoodLog.WatchRange(db, RequireProfile(), from, to, cancellationToken);

    /// <summary>Fires now and whenever the households or their foods change (<see cref="FoodLibrary.WatchChoices"/>).</summary>
    public IAsyncEnumerable<List<WorkoutLog.ChangeStamp>> WatchChoices(CancellationToken cancellationToken) =>
        FoodLibrary.WatchChoices(db, RequireProfile(), cancellationToken);

    public Task<List<FoodRow>> SearchAsync(string? query, string? householdId = null) => FoodLibrary.SearchAsync(db, query, 20, householdId);

    /// <summary>The USDA catalogue, searched online; the result says when it couldn't be (offline, signed out).</summary>
    public Task<CatalogueSearchResult> SearchCatalogueAsync(string query, CancellationToken cancellationToken = default) =>
        catalogue.SearchAsync(query, 20, cancellationToken);

    /// <summary>Copies a catalogue food into the household (or finds the copy already there) and returns the copy's id.</summary>
    public Task<string> CopyFromCatalogueAsync(string householdId, FoodRow catalogueFood) =>
        FoodLibrary.CopyFromCatalogueAsync(db, householdId, catalogueFood, clock);

    /// <summary>Looks a barcode up: the household's foods, then the online sources (<see cref="BarcodeLookup"/>).</summary>
    public Task<BarcodeLookupResult> LookUpBarcodeAsync(string code, CancellationToken cancellationToken = default) =>
        barcodes.LookUpAsync(code, cancellationToken);

    public Task<List<FoodRow>> RecentAsync() => FoodLibrary.RecentAsync(db, RequireProfile(), 8);

    public Task<List<FoodRow>> FavoriteFoodsAsync() => FoodFavorites.FoodsAsync(db, RequireProfile());

    public Task<List<RecipeRow>> FavoriteRecipesAsync() => FoodFavorites.RecipesAsync(db, RequireProfile());

    public Task SetFavoriteFoodAsync(string foodId, bool favorite) => FoodFavorites.SetFoodAsync(db, RequireProfile(), foodId, favorite, clock);

    public Task SetFavoriteRecipeAsync(string recipeId, bool favorite) => FoodFavorites.SetRecipeAsync(db, RequireProfile(), recipeId, favorite, clock);

    public Task<IReadOnlyList<SavedMeal>> FavoriteSavedMealsAsync() => FoodFavorites.SavedMealsAsync(db, RequireProfile());

    public Task SetFavoriteSavedMealAsync(string savedMealId, bool favorite) => FoodFavorites.SetSavedMealAsync(db, RequireProfile(), savedMealId, favorite, clock);

    /// <summary>The water logged on a day, now and after every change.</summary>
    public IAsyncEnumerable<List<WaterEntryRow>> WatchWater(DateOnly date, CancellationToken cancellationToken) =>
        WaterLog.WatchDay(db, RequireProfile(), date, cancellationToken);

    /// <summary>Logs water; throws <see cref="ArgumentException"/> for a volume that can't be stored.</summary>
    public Task<string> AddWaterAsync(DateOnly date, double volume, string unit) => WaterLog.AddAsync(db, RequireProfile(), date, volume, unit, clock);

    public Task DeleteWaterAsync(string entryId) => WaterLog.DeleteAsync(db, RequireProfile(), entryId);

    /// <summary>The profile's daily water target (empty when none is set), now and after every change.</summary>
    public IAsyncEnumerable<List<WaterTargetRow>> WatchWaterTarget(CancellationToken cancellationToken) =>
        WaterTargetStore.Watch(db, RequireProfile(), cancellationToken);

    /// <summary>Sets the daily water target; throws <see cref="ArgumentException"/> for a volume that can't be stored.</summary>
    public Task SaveWaterTargetAsync(double volume, string unit) => WaterTargetStore.SaveAsync(db, RequireProfile(), volume, unit, clock);

    public Task DeleteWaterTargetAsync() => WaterTargetStore.DeleteAsync(db, RequireProfile());

    public Task<FoodRow?> FoodAsync(string id) => FoodLibrary.GetAsync(db, id);

    public Task<string> LogAsync(
        string foodId, string meal, DateOnly date, double quantity, string? unit, string? portionName, string entryMethod = FoodLog.SearchEntry) =>
        FoodLog.LogFoodAsync(db, RequireProfile(), foodId, meal, date, quantity, unit, portionName, clock, entryMethod);

    public Task<string> QuickAddAsync(string meal, DateOnly date, string? name, double? energy, double? protein, double? carbohydrate, double? fat) =>
        FoodLog.QuickAddAsync(db, RequireProfile(), meal, date, name, energy, protein, carbohydrate, fat, clock);

    public Task<List<RecipeRow>> SearchRecipesAsync(string? query) => Recipes.SearchAsync(db, query, 20);

    /// <summary>Every household recipe with its ingredients, for the recipe list.</summary>
    public Task<IReadOnlyList<RecipeDetail>> AllRecipesAsync() => Recipes.ListAsync(db);

    public Task<RecipeDetail?> RecipeAsync(string id) => Recipes.GetAsync(db, id);

    public Task<string> CreateRecipeAsync(string householdId, RecipeInput input) => Recipes.CreateAsync(db, householdId, input, clock);

    public Task UpdateRecipeAsync(string id, RecipeInput input) => Recipes.UpdateAsync(db, id, input, clock);

    public Task DeleteRecipeAsync(string id) => Recipes.DeleteAsync(db, id);

    public Task<string> LogRecipeAsync(string recipeId, string meal, DateOnly date, double quantity, string unit) =>
        FoodLog.LogRecipeAsync(db, RequireProfile(), recipeId, meal, date, quantity, unit, clock);

    public Task UpdateEntryAsync(string entryId, FoodLogEdit edit) => FoodLog.UpdateAsync(db, RequireProfile(), entryId, edit, clock);

    /// <summary>Copies entries to a day, into one meal (<see cref="FoodLog.CopyAsync"/>).</summary>
    public Task CopyMealAsync(IReadOnlyList<string> entryIds, DateOnly date, string meal) =>
        FoodLog.CopyAsync(db, RequireProfile(), entryIds, date, meal, clock);

    /// <summary>Copies a day's entries, each into its own meal, and its water to another day (<see cref="FoodLog.CopyDayAsync"/>).</summary>
    public Task CopyDayAsync(IReadOnlyList<string> entryIds, IReadOnlyList<string> waterIds, DateOnly date) =>
        FoodLog.CopyDayAsync(db, RequireProfile(), entryIds, waterIds, date, clock);

    public Task DeleteAsync(string entryId) => FoodLog.DeleteAsync(db, RequireProfile(), entryId);

    /// <summary>The most saved meals listed at once; the rest are found by searching.</summary>
    public const int SavedMealLimit = 20;

    /// <summary>The profile's saved meals matching <paramref name="query"/> (any, when it is empty), at most <see cref="SavedMealLimit"/>.</summary>
    public Task<IReadOnlyList<SavedMeal>> SearchSavedMealsAsync(string? query) => SavedMeals.SearchAsync(db, RequireProfile(), query, SavedMealLimit);

    /// <summary>Saves the profile's entries, in this order, as a meal; throws <see cref="ArgumentException"/> for a name or list that can't be saved.</summary>
    public Task<string> SaveMealAsync(string name, IReadOnlyList<string> entryIds) => SavedMeals.SaveAsync(db, RequireProfile(), name, entryIds, clock);

    public Task<IReadOnlyList<string>> LogSavedMealAsync(string savedMealId, string meal, DateOnly date) =>
        SavedMeals.LogAsync(db, RequireProfile(), savedMealId, meal, date, clock);

    public Task DeleteSavedMealAsync(string savedMealId) => SavedMeals.DeleteAsync(db, RequireProfile(), savedMealId);

    /// <summary>The profile's targets row (empty when none is saved), now and after every change.</summary>
    public IAsyncEnumerable<List<NutritionTargetRow>> WatchTargets(CancellationToken cancellationToken) =>
        NutritionTargetStore.Watch(db, RequireProfile(), cancellationToken);

    public Task<NutritionTargetRow?> TargetsAsync() => NutritionTargetStore.GetAsync(db, RequireProfile());

    /// <summary>Saves how the profile's targets are set; throws <see cref="ArgumentException"/> for settings that can't be stored.</summary>
    public Task SaveTargetsAsync(TargetSettings settings) => NutritionTargetStore.SaveAsync(db, RequireProfile(), settings, clock);

    public Task<string> AddFoodAsync(string householdId, FoodInput input) => FoodLibrary.AddAsync(db, householdId, input, clock);

    /// <summary>Saves what changed between the food as the editor showed it and <paramref name="input"/> (<see cref="FoodLibrary.UpdateAsync"/>).</summary>
    public Task UpdateFoodAsync(FoodRow shown, FoodInput input) => FoodLibrary.UpdateAsync(db, shown, input, clock);

    /// <summary>Deletes a household food; throws <see cref="InvalidOperationException"/> naming the recipes that use it.</summary>
    public Task DeleteFoodAsync(string foodId) => FoodLibrary.DeleteAsync(db, foodId);

    public Task<List<WorkoutService.HouseholdChoice>> HouseholdsAsync() => db.GetAll<WorkoutService.HouseholdChoice>(
        "SELECT h.id AS Id, h.name AS Name FROM households h JOIN household_members m ON m.household_id = h.id " +
        "WHERE m.profile_id = ? ORDER BY h.name", [RequireProfile()]);

    private string RequireProfile() =>
        profiles.Profile?.Id ?? throw new InvalidOperationException("The profile hasn't synced to this device yet.");
}
