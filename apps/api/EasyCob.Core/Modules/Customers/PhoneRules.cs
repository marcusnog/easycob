namespace EasyCob.Core.Modules.Customers;

public static class PhoneRules
{
    public static string? Normalize(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        if (value.Any(x => !char.IsAsciiDigit(x) && x is not ('+' or '(' or ')' or '-' or ' '))) return null;
        if (value.Count(x => x == '+') > 1 || (value.Contains('+') && !value.TrimStart().StartsWith('+'))) return null;
        var digits = new string(value.Where(char.IsAsciiDigit).ToArray());
        if (!value.TrimStart().StartsWith('+') && digits.Length is 10 or 11) digits = "55" + digits;
        return digits.Length is >= 10 and <= 15 && digits[0] != '0' ? "+" + digits : null;
    }
}
