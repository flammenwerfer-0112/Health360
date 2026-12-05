using Health360.Domain.Nutrition;

namespace Health360.Contracts.Ai;

/// <summary>
/// <c>POST /ai/label-ocr</c>: one photo of a packaged food's nutrition label, resized and stripped of its metadata on
/// the device (PLAN.md §2.5). The server strips it again before it reaches Claude, and refuses anything that isn't a
/// well-formed JPEG.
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
/// <param name="Basis"><c>g</c> or <c>ml</c>: the unit of the per-100 column and of the serving's metric amount. Null when the label gives neither.</param>
/// <param name="ServingSizeText">The serving size exactly as printed, household measure included, such as <c>2/3 cup (55g)</c>.</param>
/// <param name="ServingSize">The serving's metric amount in <paramref name="Basis"/> units, as printed (55 for <c>2/3 cup (55g)</c>).</param>
/// <param name="PerServing">The per-serving column, or null when the label has none.</param>
/// <param name="Per100">The per-100 g or per-100 ml column, or null when the label has none.</param>
/// <param name="Allergens">Allergens the label declares, as printed; empty when it declares none or none can be seen.</param>
public sealed record LabelOcrOutput(
    bool Readable,
    string? ProductName,
    string? Basis,
    string? ServingSizeText,
    double? ServingSize,
    LabelOcrValues? PerServing,
    LabelOcrValues? Per100,
    IReadOnlyList<string> Allergens)
{
    /// <summary>The basis as Domain names it, or null when the label gave none. A method, so it stays out of the schema.</summary>
    public FoodBasis? ToFoodBasis() => Basis switch
    {
        "g" => FoodBasis.Mass,
        "ml" => FoodBasis.Volume,
        _ => null,
    };

    /// <summary>
    /// The reading the label checks take. Without a basis the weight checks can't run (grams can only be compared with
    /// grams), so it is read as a volume, which skips them; the energy and column checks still run.
    /// </summary>
    public LabelReading ToReading() =>
        new(ToFoodBasis() ?? FoodBasis.Volume, ServingSize, PerServing?.ToValues(), Per100?.ToValues());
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
