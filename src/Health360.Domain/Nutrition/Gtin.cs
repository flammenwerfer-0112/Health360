namespace Health360.Domain.Nutrition;

/// <summary>
/// A GTIN (EAN-8, UPC-A, EAN-13 or GTIN-14) as scanned. Different sources write the same product with different
/// lengths (a UPC-A has no leading zero where the EAN-13 has one), so lookups compare the 14-digit form.
/// </summary>
public static class Gtin
{
    /// <summary>
    /// The 14-digit form of <paramref name="code"/>, left-padded with zeros, or null when it is not 8, 12, 13 or 14
    /// digits or its check digit is wrong (a misread scan).
    /// </summary>
    public static string? Normalize(string? code)
    {
        if (code is null)
        {
            return null;
        }

        var digits = code.Trim();
        if (digits.Length is not (8 or 12 or 13 or 14))
        {
            return null;
        }

        var sum = 0;
        for (var i = 0; i < digits.Length; i++)
        {
            if (digits[i] is < '0' or > '9')
            {
                return null;
            }

            // Counting from the right, the check digit has weight 1, then 3, 1, 3, ...
            if (i < digits.Length - 1)
            {
                var weight = (digits.Length - 1 - i) % 2 == 1 ? 3 : 1;
                sum += (digits[i] - '0') * weight;
            }
        }

        var check = (10 - (sum % 10)) % 10;
        return check == digits[^1] - '0' ? digits.PadLeft(14, '0') : null;
    }

    /// <summary>
    /// The UPC-A that a UPC-E symbol encodes, or null when <paramref name="upcE"/> is not one. A UPC-E is 8 digits:
    /// number system 0 or 1, six digits and the UPC-A's check digit; the zeros suppressed from the UPC-A depend on the
    /// sixth digit (GS1 General Specifications, UPC-E zero suppression). A scanner reports which symbology it read,
    /// and the caller expands only a UPC-E: the same 8 digits read as an EAN-8 are another product.
    /// </summary>
    public static string? ExpandUpcE(string? upcE)
    {
        var code = upcE?.Trim();
        if (code is not { Length: 8 } || code[0] is not ('0' or '1') || !code.All(char.IsAsciiDigit))
        {
            return null;
        }

        var d = code.AsSpan(1, 6);
        var body = d[5] switch
        {
            '0' or '1' or '2' => $"{d[0]}{d[1]}{d[5]}0000{d[2]}{d[3]}{d[4]}",
            '3' => $"{d[0]}{d[1]}{d[2]}00000{d[3]}{d[4]}",
            '4' => $"{d[0]}{d[1]}{d[2]}{d[3]}00000{d[4]}",
            _ => $"{d[0]}{d[1]}{d[2]}{d[3]}{d[4]}0000{d[5]}",
        };
        var upcA = code[0] + body + code[7];
        return Normalize(upcA) is null ? null : upcA;
    }

    /// <summary>
    /// True when <paramref name="gtin14"/> (the 14-digit form from <see cref="Normalize"/>) is a restricted circulation
    /// number: a code a store or region assigns for itself, such as a variable-measure deli or produce label, which
    /// different stores reuse for different products, so it doesn't name one product worldwide. Per the GS1 prefix
    /// list (gs1.org/prefixes): GS1 prefixes 020–029 and 200–299 (within a geographic region) and 040–049 (within a
    /// company), a GTIN-13 starting 0000000 (company internal), and a GTIN-8 starting 0 or 2. A 14-digit form starting
    /// with six zeros is a GTIN-8, since GS1 leaves the GTIN-13 prefixes 0000001–0000099 unused to avoid that clash.
    /// </summary>
    public static bool IsRestrictedCirculation(string gtin14)
    {
        ArgumentNullException.ThrowIfNull(gtin14);
        if (gtin14.Length != 14 || !gtin14.All(char.IsAsciiDigit))
        {
            throw new ArgumentException("Expected the 14-digit form of a GTIN.", nameof(gtin14));
        }

        if (gtin14.StartsWith("000000", StringComparison.Ordinal))
        {
            return gtin14[6] is '0' or '2';
        }

        if (gtin14.AsSpan(1).StartsWith("0000000"))
        {
            return true;
        }

        var prefix = int.Parse(gtin14.AsSpan(1, 3), System.Globalization.CultureInfo.InvariantCulture);
        return prefix is (>= 20 and <= 29) or (>= 40 and <= 49) or (>= 200 and <= 299);
    }
}
