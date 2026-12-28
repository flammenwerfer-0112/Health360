using System.Globalization;
using Health360.Domain.Units;

namespace Health360.Domain.Tests.Units;

public class DecimalsTests
{
    [Theory]
    [InlineData(0, "0")]
    [InlineData(1.23, "1.23")]
    [InlineData(-123.4567, "-123.4567")]
    [InlineData(0.0024, "0.0024")]
    [InlineData(0.000001, "0.000001")]
    [InlineData(2.5, "2.5")]
    [InlineData(100, "100")]
    [InlineData(0.1 + 0.2, "0.3")]
    [InlineData(1.0 / 3, "0.333333333333333")]
    [InlineData(123456789012345, "123456789012345")]
    public void Reads_a_double_to_15_significant_digits(double value, string expected) =>
        Assert.Equal(expected, Decimals.FromDouble(value).ToString(CultureInfo.InvariantCulture));

    [Theory]
    [InlineData(1e300)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public void Refuses_a_value_decimal_cannot_hold(double value) =>
        Assert.Throws<OverflowException>(() => Decimals.FromDouble(value));
}
