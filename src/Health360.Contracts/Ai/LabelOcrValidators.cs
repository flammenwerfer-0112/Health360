using FluentValidation;

namespace Health360.Contracts.Ai;

/// <summary>Checks a label photo before any model call: base64 of a JPEG no larger than Claude accepts.</summary>
public sealed class LabelOcrRequestValidator : AbstractValidator<LabelOcrRequest>
{
    /// <summary>The Messages API's limit for one base64 image. The device resizes far below it.</summary>
    public const int MaxImageBytes = 5 * 1024 * 1024;

    // Base64 needs 4 characters for every 3 bytes.
    private const int MaxImageChars = (MaxImageBytes + 2) / 3 * 4;

    public LabelOcrRequestValidator()
    {
        RuleFor(x => x.Image)
            .Cascade(CascadeMode.Stop)
            .NotEmpty().WithMessage("Send the photo.")
            .MaximumLength(MaxImageChars).WithMessage("The photo is too large. Resize it before sending.")
            .Must(BeBase64).WithMessage("The photo must be base64.");
    }

    /// <summary>The decoded image, or null when <paramref name="image"/> is not base64.</summary>
    public static byte[]? Decode(string? image)
    {
        if (string.IsNullOrEmpty(image))
        {
            return null;
        }

        var bytes = new byte[image.Length / 4 * 3];
        return Convert.TryFromBase64String(image, bytes, out var written) ? bytes[..written] : null;
    }

    private static bool BeBase64(string image) => Decode(image) is not null;
}

/// <summary>
/// Checks Claude's reading of a label again on the server. The schema fixes the shape; this checks what the schema
/// can't: values that are numbers and not negative, a basis for every metric amount, an empty reading for an
/// unreadable photo, and lengths. Whether the values agree with each other is not checked here: that is
/// <see cref="Domain.Nutrition.LabelChecks"/>'s job, and a disagreement is shown to the user, never sent back.
/// </summary>
public sealed class LabelOcrOutputValidator : AbstractValidator<LabelOcrOutput>
{
    /// <summary>More than any printed energy, in kcal or kJ, or any printed weight, in g, can be.</summary>
    public const double MaxValue = 100000;

    public LabelOcrOutputValidator()
    {
        RuleFor(x => x.Basis).Must(b => b is null or "g" or "ml").WithMessage("'Basis' must be g, ml or null.");
        RuleFor(x => x.ProductName).Must(n => n is null || n.Trim().Length is >= 1 and <= 200)
            .WithMessage("'Product Name' must be null or 1 to 200 characters.");
        RuleFor(x => x.ServingSizeText).Must(t => t is null || t.Trim().Length is >= 1 and <= 120)
            .WithMessage("'Serving Size Text' must be null or 1 to 120 characters.");
        RuleFor(x => x.ServingSize).Must(s => s is null || (double.IsFinite(s.Value) && s.Value > 0 && s.Value <= MaxValue))
            .WithMessage("'Serving Size' must be null or a number more than 0.");
        RuleFor(x => x.Basis).NotNull().When(x => x.ServingSize is not null || x.Per100 is not null)
            .WithMessage("'Basis' must say whether the serving size and the per-100 column are in g or ml.");
        RuleFor(x => x.PerServing!).SetValidator(new LabelOcrValuesValidator()).When(x => x.PerServing is not null);
        RuleFor(x => x.Per100!).SetValidator(new LabelOcrValuesValidator()).When(x => x.Per100 is not null);
        RuleFor(x => x.Allergens).Must(a => a.Count <= 20).WithMessage("List at most 20 allergens.");
        RuleForEach(x => x.Allergens).Must(a => a is not null && a.Trim().Length is >= 1 and <= 60)
            .WithMessage("Each allergen must be 1 to 60 characters.");

        RuleFor(x => x).Must(x => x.PerServing is not null || x.Per100 is not null).When(x => x.Readable)
            .WithMessage("A readable label must have a per-serving or a per-100 column. If neither can be read, set 'Readable' to false.")
            .OverridePropertyName("Readable");
        RuleFor(x => x)
            .Must(x => x.ProductName is null && x.Basis is null && x.ServingSizeText is null && x.ServingSize is null
                && x.PerServing is null && x.Per100 is null && x.Allergens.Count == 0)
            .When(x => !x.Readable)
            .WithMessage("When 'Readable' is false, every other field must be null or empty.")
            .OverridePropertyName("Readable");
    }
}

public sealed class LabelOcrValuesValidator : AbstractValidator<LabelOcrValues>
{
    public LabelOcrValuesValidator()
    {
        Value(x => x.EnergyKcal);
        Value(x => x.EnergyKj);
        Value(x => x.Protein);
        Value(x => x.Carbohydrate);
        Value(x => x.Fat);
        Value(x => x.Fiber);
        Value(x => x.SugarAlcohols);
        Value(x => x.Alcohol);
        Value(x => x.OrganicAcids);
        RuleFor(x => x)
            .Must(x => x.EnergyKcal is not null || x.EnergyKj is not null || x.Protein is not null || x.Carbohydrate is not null
                || x.Fat is not null || x.Fiber is not null || x.SugarAlcohols is not null || x.Alcohol is not null
                || x.OrganicAcids is not null)
            .WithMessage("A column must have at least one value; use null for a column the label doesn't have.")
            .OverridePropertyName("Values");
    }

    private void Value(System.Linq.Expressions.Expression<Func<LabelOcrValues, double?>> value) =>
        RuleFor(value).Must(v => v is null || (double.IsFinite(v.Value) && v.Value >= 0 && v.Value <= LabelOcrOutputValidator.MaxValue))
            .WithMessage("{PropertyName} must be null or a number from 0 up.");
}
