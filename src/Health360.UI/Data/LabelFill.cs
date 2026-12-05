using Health360.Contracts.Ai;
using Health360.Domain.Nutrition;

namespace Health360.UI.Data;

/// <summary>A New food field the label checks found suspect.</summary>
public enum LabelFormField
{
    Per,
    Energy,
    Protein,
    Carbohydrate,
    Fat,
    Serving,
}

/// <summary>
/// One column of a label reading, as the New food form takes it: the values as printed for <see cref="Per"/> g or ml,
/// with the fields the label checks found suspect. Nothing here is saved; the member checks it and saves the form.
/// </summary>
/// <param name="Name">The product name read from the label, or "".</param>
/// <param name="Basis"><c>g</c> or <c>ml</c>.</param>
/// <param name="Per">The amount the values are for: 100, or the serving's metric amount; null when none is printed.</param>
/// <param name="Kcal">Energy as printed in kcal, or null.</param>
/// <param name="Kj">Energy as printed in kJ, or null.</param>
/// <param name="Protein">Protein in g as printed, or null.</param>
/// <param name="Carbohydrate">Carbohydrate in g as printed, or null.</param>
/// <param name="Fat">Fat in g as printed, or null.</param>
/// <param name="Serving">The serving's amount in <paramref name="Basis"/>, offered as a portion; null when not printed in that unit.</param>
/// <param name="Suspect">The form fields the label checks found suspect in this column.</param>
public sealed record LabelFill(
    string Name, string Basis, double? Per, double? Kcal, double? Kj, double? Protein, double? Carbohydrate, double? Fat,
    double? Serving, IReadOnlySet<LabelFormField> Suspect)
{
    /// <summary>
    /// The columns of <paramref name="reading"/> the form can take, per-100 first: a column is offered only with a
    /// unit the form knows (a per-serving column also without a metric amount, which the member then types).
    /// </summary>
    public static IReadOnlyList<LabelColumn> Columns(LabelOcrOutput reading)
    {
        ArgumentNullException.ThrowIfNull(reading);
        var columns = new List<LabelColumn>(2);
        if (reading.Per100 is not null && reading.Per100Unit is "g" or "ml")
        {
            columns.Add(LabelColumn.Per100);
        }

        if (reading.PerServing is not null && (reading.ServingSizeUnit ?? reading.Per100Unit) is "g" or "ml")
        {
            columns.Add(LabelColumn.PerServing);
        }

        return columns;
    }

    /// <summary>
    /// The <paramref name="column"/> of <paramref name="reading"/> for the form, with the fields that the issues
    /// concerning it (or comparing the two columns) name.
    /// </summary>
    public static LabelFill From(LabelOcrOutput reading, IReadOnlyList<LabelIssue> issues, LabelColumn column)
    {
        ArgumentNullException.ThrowIfNull(reading);
        ArgumentNullException.ThrowIfNull(issues);
        if (!Columns(reading).Contains(column))
        {
            throw new ArgumentException("The reading has no such column the form can take.", nameof(column));
        }

        var name = reading.ProductName?.Trim() ?? "";
        var suspect = new HashSet<LabelFormField>();
        foreach (var issue in issues.Where(i => i.Column is null || i.Column == column))
        {
            foreach (var field in issue.Fields)
            {
                if (Map(field, column) is { } mapped)
                {
                    suspect.Add(mapped);
                }
            }
        }

        if (column == LabelColumn.Per100)
        {
            var basis = reading.Per100Unit!;
            var serving = reading.ServingSizeUnit == basis ? reading.ServingSize : null;
            return Of(name, basis, 100, reading.Per100!, serving, suspect);
        }

        // Per serving: the values are for the serving's metric amount, which is also offered as "1 serving".
        var unit = (reading.ServingSizeUnit ?? reading.Per100Unit)!;
        var per = reading.ServingSizeUnit is not null ? reading.ServingSize : null;
        if (per is null)
        {
            suspect.Add(LabelFormField.Per);
        }

        return Of(name, unit, per, reading.PerServing!, per, suspect);
    }

    private static LabelFill Of(string name, string basis, double? per, LabelOcrValues values, double? serving, HashSet<LabelFormField> suspect) =>
        new(name, basis, per, values.EnergyKcal, values.EnergyKj, values.Protein, values.Carbohydrate, values.Fat, serving, suspect);

    // The serving size is the amount a per-serving column is for, and only an offered portion with the per-100 one.
    private static LabelFormField? Map(LabelField field, LabelColumn column) => field switch
    {
        LabelField.EnergyKcal or LabelField.EnergyKj => LabelFormField.Energy,
        LabelField.Protein => LabelFormField.Protein,
        LabelField.Carbohydrate => LabelFormField.Carbohydrate,
        LabelField.Fat => LabelFormField.Fat,
        LabelField.ServingSize => column == LabelColumn.PerServing ? LabelFormField.Per : LabelFormField.Serving,
        _ => null,
    };
}
