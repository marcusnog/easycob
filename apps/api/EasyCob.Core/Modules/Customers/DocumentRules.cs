namespace EasyCob.Core.Modules.Customers;

public static class DocumentRules
{
    public static string? Normalize(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        if (value.Any(x => !char.IsAsciiDigit(x) && x is not ('.' or '-' or '/' or ' '))) return null;
        var document = new string(value.Where(char.IsAsciiDigit).ToArray());
        return document.Length == 0 ? null : document;
    }

    public static bool IsValid(string? document)
    {
        if (document is null || (document.Length != 11 && document.Length != 14) || document.Distinct().Count() == 1 || document.Any(x => !char.IsAsciiDigit(x))) return false;
        var firstWeights = document.Length == 11 ? new[] { 10, 9, 8, 7, 6, 5, 4, 3, 2 } : new[] { 5, 4, 3, 2, 9, 8, 7, 6, 5, 4, 3, 2 };
        var secondWeights = document.Length == 11 ? new[] { 11, 10, 9, 8, 7, 6, 5, 4, 3, 2 } : new[] { 6, 5, 4, 3, 2, 9, 8, 7, 6, 5, 4, 3, 2 };
        return Digit(document, firstWeights) == document[^2] - '0' && Digit(document, secondWeights) == document[^1] - '0';
    }

    private static int Digit(string document, int[] weights)
    {
        var sum = 0;
        for (var i = 0; i < weights.Length; i++) sum += (document[i] - '0') * weights[i];
        var remainder = sum % 11;
        return remainder < 2 ? 0 : 11 - remainder;
    }
}
