using Health360.UI.Data;

namespace Health360.UI.Tests;

public sealed class ScannedCodeTests
{
    [Theory]
    [InlineData("4006381333931", false, "4006381333931")] // EAN-13
    [InlineData("036000291452", false, "036000291452")] // UPC-A
    [InlineData("96385074", false, "96385074")] // EAN-8: the same 8 digits as a UPC-E would be another product
    [InlineData("01234565", true, "012345000065")] // UPC-E, expanded
    [InlineData("012345000065", true, "012345000065")] // UPC-E a scanner already expanded
    [InlineData(" 036000291452 ", false, "036000291452")]
    public void A_retail_code_becomes_the_code_the_lookup_takes(string value, bool isUpcE, string expected) =>
        Assert.Equal(expected, ScannedCode.FromRetail(value, isUpcE));

    [Theory]
    [InlineData(null, false)]
    [InlineData("", false)]
    [InlineData("036000291453", false)] // wrong check digit: a misread
    [InlineData("01234566", true)] // a UPC-E with a wrong check digit
    [InlineData("01234503", true)] // a misread UPC-E whose digits happen to be a valid EAN-8
    [InlineData("https://example.com", false)]
    public void Anything_else_is_not_read(string? value, bool isUpcE) => Assert.Null(ScannedCode.FromRetail(value, isUpcE));
}
