using Health360.Domain.Nutrition;

namespace Health360.Contracts.Ai;

/// <summary>
/// <c>POST /ai/label-ocr</c>: one photo of a packaged food's nutrition label, turned upright, resized and stripped of
/// its metadata on the device (PLAN.md §2.5). The server refuses anything that isn't a well-formed JPEG already
/// stripped, so no metadata can reach Claude and no orientation tag is needed to show the photo the right way up.
/// </summary>
/// <param name="Image">The JPEG, base64-encoded.</param>
public sealed record LabelOcrRequest(string Image);

/// <summary>
/// What Claude must return for a label photo (docs/FEATURES.md, Nutrition-label OCR). Every value is copied from the
/// label as printed, never computed: null when it isn't printed or can't be read, so a misread is left for the user
/// rather than guessed. The server's label checks (<see cref="LabelChecks"/>) then point the confirm screen at what
/// looks wrong.
/// </summary>
/// <param name="Readable">False when the photo shows no nutrition label that can be read; every other field is then empty.</param>
/// <param name="ProductName">The product's name when the photo shows it, else null.</param>
/// <param name="ServingSizeText">The serving size exactly as printed, household measure included, such as <c>2/3 cup (55g)</c>.</param>
/// <param name="ServingSize">The serving's metric amount as printed (55 for <c>2/3 cup (55g)</c>), or null when none is printed.</param>
/// <param name="ServingSizeUnit"><c>g</c> or <c>ml</c>, the unit of <paramref name="ServingSize"/>; null with it.</param>
/// <param name="PerServing">The per-serving column, or null when the label has none.</param>
/// <param name="Per100">The per-100 column, or null when the label has none.</param>
/// <param name="Per100Unit"><c>g</c> or <c>ml</c>: whether <paramref name="Per100"/> is per 100 g or per 100 ml; null with it.</param>
/// <param name="Allergens">Allergens the label declares, as printed; empty when it declares none or none can be seen.</param>
public sealed record LabelOcrOutput(
    bool Readable,
    string? ProductName,
    string? ServingSizeText,
    double? ServingSize,
    string? ServingSizeUnit,
    LabelOcrValues? PerServing,
    LabelOcrValues? Per100,
    string? Per100Unit,
    IReadOnlyList<string> Allergens)
{
    /// <summary>
    /// The food's basis as Domain names it: the per-100 column's unit, else the serving's, else null. A method, so it
    /// stays out of the schema.
    /// </summary>
    public FoodBasis? ToFoodBasis() => Unit(Per100Unit) ?? Unit(ServingSizeUnit);

    /// <summary>
    /// The reading the label checks take. A serving amount in another unit than the basis (grams against a per-100 ml
    /// column) can't be compared with it without the food's density, so it is left out: the column and per-serving
    /// weight checks then don't run. Without any basis the weight checks can't run either (grams can only be compared
    /// with grams), so it is read as a volume, which skips them. The energy checks always run.
    /// </summary>
    public LabelReading ToReading()
    {
        var basis = ToFoodBasis();
        var serving = Unit(ServingSizeUnit) is { } unit && unit == basis ? ServingSize : null;
        return new(basis ?? FoodBasis.Volume, serving, PerServing?.ToValues(), Per100?.ToValues());
    }

    private static FoodBasis? Unit(string? unit) => unit switch
    {
        "g" => FoodBasis.Mass,
        "ml" => FoodBasis.Volume,
        _ => null,
    };
}

/// <summary>
/// One column of the label as printed: energy in kcal and kJ, the rest in grams. Null when not printed or not
/// readable; a "less than" or "trace" amount is 0.
/// </summary>
public sealed record LabelOcrValues(
    double? EnergyKcal,
    double? EnergyKj,
    double? Protein,
    double? Carbohydrate,
    double? Fat,
    double? Fiber,
    double? SugarAlcohols,
    double? Alcohol,
    double? OrganicAcids)
{
    public LabelValues ToValues() =>
        new(EnergyKcal, EnergyKj, Protein, Carbohydrate, Fat, Fiber, SugarAlcohols, Alcohol, OrganicAcids);
}

/// <summary>
/// The label as Claude read it, with the label checks' findings, for the confirm screen. Nothing is saved: the user
/// confirms or corrects every value first.
/// </summary>
/// <param name="Reading">Claude's output, after the server validated it.</param>
/// <param name="Issues">Fields that look misread, from <see cref="LabelChecks"/>, not from the model.</param>
/// <param name="Model">The model that answered (after any server-side fallback).</param>
/// <param name="Usage">Tokens billed.</param>
public sealed record LabelOcrResponse(LabelOcrOutput Reading, IReadOnlyList<LabelIssue> Issues, string Model, AiUsage Usage);
