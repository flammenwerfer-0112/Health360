using Health360.Domain.Nutrition;

namespace Health360.Domain.Tests.Nutrition;

public class GtinTests
{
    [Theory]
    [InlineData("036000291452", "00036000291452")] // UPC-A
    [InlineData("0036000291452", "00036000291452")] // the same product as an EAN-13
    [InlineData("4006381333931", "04006381333931")] // EAN-13
    [InlineData("96385074", "00000096385074")] // EAN-8
    [InlineData("00036000291452", "00036000291452")] // GTIN-14
    [InlineData(" 036000291452 ", "00036000291452")]
    public void Valid_codes_become_the_14_digit_form(string code, string expected) => Assert.Equal(expected, Gtin.Normalize(code));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("036000291453")] // wrong check digit: a misread scan
    [InlineData("03600029145")] // 11 digits
    [InlineData("0360002914a2")]
    [InlineData("-36000291452")]
    public void Invalid_codes_are_null(string? code) => Assert.Null(Gtin.Normalize(code));

    [Theory]
    [InlineData("01234505", "012000003455")] // sixth digit 0, 1 or 2: the manufacturer's last digit
    [InlineData("01234531", "012300000451")] // sixth digit 3
    [InlineData("01234543", "012340000053")] // sixth digit 4
    [InlineData("01234565", "012345000065")] // sixth digit 5 to 9: the product's last digit
    [InlineData("11234562", "112345000062")] // number system 1
    [InlineData(" 01234565 ", "012345000065")]
    public void A_upc_e_expands_to_its_upc_a(string upcE, string upcA)
    {
        Assert.Equal(upcA, Gtin.ExpandUpcE(upcE));
        Assert.NotNull(Gtin.Normalize(upcA));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("01234566")] // wrong check digit
    [InlineData("21234565")] // number system 2 is not a UPC-E
    [InlineData("0123456")]
    [InlineData("012345650")]
    [InlineData("0123456a")]
    public void Anything_else_is_not_a_upc_e(string? code) => Assert.Null(Gtin.ExpandUpcE(code));
    [Theory]
    [InlineData("2000000000008")] // EAN-13, GS1 prefix 200: a store's own code within a region
    [InlineData("212345678992")] // UPC-A number system 2 (GS1 prefix 021): a weighed item
    [InlineData("412345678996")] // UPC-A number system 4 (GS1 prefix 041): within a company
    [InlineData("0450000000003")] // GS1 prefix 045
    [InlineData("0000000123457")] // GTIN-13 starting 0000000: company internal
    [InlineData("20000004")] // GTIN-8 starting 2
    [InlineData("00000000")] // GTIN-8 starting 0
    public void Restricted_circulation_numbers_are_recognised(string code) =>
        Assert.True(Gtin.IsRestrictedCirculation(Gtin.Normalize(code)!));

    [Theory]
    [InlineData("3017620422003")] // EAN-13, France
    [InlineData("036000291452")] // UPC-A number system 0
    [InlineData("4006381333931")] // EAN-13, Germany (prefix 400, not 040)
    [InlineData("96385074")] // GTIN-8
    [InlineData("50001125")] // GTIN-8, GS1-8 prefix 500
    [InlineData("10036000291459")] // GTIN-14 with an indicator digit, of a UPC-A
    public void Trade_item_numbers_are_not_restricted(string code) =>
        Assert.False(Gtin.IsRestrictedCirculation(Gtin.Normalize(code)!));

    [Theory]
    [InlineData("036000291452")]
    [InlineData("0003600029145a")]
    public void Only_the_14_digit_form_is_accepted(string code) =>
        Assert.Throws<ArgumentException>(() => Gtin.IsRestrictedCirculation(code));
}
