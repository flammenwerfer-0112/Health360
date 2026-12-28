using System.Globalization;

namespace Health360.Domain.Units;

public static class Decimals
{
    /// <summary>
    /// The decimal a double stands for, to 15 significant digits: 1.23 gives 1.23m. A cast no longer does this. Since
    /// .NET 11 it keeps the double's binary error (1.229999999999999982236431606m).
    /// </summary>
    /// <exception cref="OverflowException">The value is not finite, or is outside decimal's range.</exception>
    public static decimal FromDouble(double value) =>
        double.IsFinite(value)
            ? decimal.Parse(value.ToString("G15", CultureInfo.InvariantCulture), NumberStyles.Float, CultureInfo.InvariantCulture)
            : throw new OverflowException("The value is not a finite number.");
}
