using System.Globalization;
using System.Text.RegularExpressions;

namespace EasyCob.Core.Modules.Messaging;

/// <summary>Catálogo fixo de campos que um template pode mapear para variáveis {{n}}.</summary>
public static class TemplateFields
{
    public static IReadOnlyList<string> All { get; } =
    [
        "cliente.nome",
        "empresa.nome",
        "cobranca.descricao",
        "cobranca.saldo",
        "parcela.numero",
        "parcela.valor",
        "parcela.vencimento",
        "parcela.dias_atraso"
    ];
}

public static partial class TemplateRenderer
{
    public const int MaxFields = 10;

    private static readonly CultureInfo PtBr = CultureInfo.GetCultureInfo("pt-BR");

    [GeneratedRegex(@"\{\{(\d+)\}\}")]
    private static partial Regex PlaceholderRegex();

    [GeneratedRegex(@"\s+")]
    private static partial Regex WhitespaceRegex();

    /// <summary>Retorna a mensagem de erro (pt-BR) ou null quando o mapeamento é válido.</summary>
    public static string? Validate(IReadOnlyList<string> parameters, string? bodyPreview)
    {
        if (parameters.Count > MaxFields)
            return $"Um template aceita no máximo {MaxFields} campos.";

        for (var i = 0; i < parameters.Count; i++)
        {
            if (string.IsNullOrWhiteSpace(parameters[i]))
                return $"Campo vazio na posição {i + 1}.";
            if (!TemplateFields.All.Contains(parameters[i]))
                return $"Campo desconhecido: {parameters[i]}.";
        }

        if (string.IsNullOrWhiteSpace(bodyPreview)) return null;

        var indices = new SortedSet<int>();
        foreach (Match match in PlaceholderRegex().Matches(bodyPreview))
        {
            if (!int.TryParse(match.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var index)
                || index < 1 || index > MaxFields)
                return $"Variável inválida no texto de exemplo: {match.Value}.";
            indices.Add(index);
        }

        var expected = indices.Count == 0 ? 0 : indices.Max;
        if (expected != parameters.Count)
            return $"O texto de exemplo tem {expected} variável(is), mas foram mapeados {parameters.Count} campo(s).";
        if (indices.Count != expected)
            return "As variáveis do texto de exemplo devem ser sequenciais, de {{1}} até {{N}}, sem lacunas.";
        return null;
    }

    /// <summary>
    /// Valores na ordem do mapeamento. A Meta rejeita parâmetros de texto com quebra de linha, tab ou mais de 4
    /// espaços seguidos: qualquer sequência de espaços em branco vira um único espaço e as pontas são removidas.
    /// </summary>
    public static IReadOnlyList<string> Render(IReadOnlyList<string> parameters, IReadOnlyDictionary<string, string> values) =>
        parameters.Select(p => values.TryGetValue(p, out var value) ? Normalize(value) : string.Empty).ToArray();

    private static string Normalize(string value) => WhitespaceRegex().Replace(value, " ").Trim();

    public static string Preview(string bodyPreview, IReadOnlyList<string> rendered) =>
        PlaceholderRegex().Replace(bodyPreview, m =>
        {
            if (!int.TryParse(m.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var index))
                return m.Value;
            return index >= 1 && index <= rendered.Count ? rendered[index - 1] : m.Value;
        });

    public static string Money(decimal value, string currency)
    {
        var code = (currency ?? string.Empty).Trim().ToUpperInvariant();
        var symbol = code switch
        {
            "BRL" => "R$",
            "USD" => "US$",
            "EUR" => "€",
            _ => code
        };
        var number = value.ToString("N2", PtBr);
        return symbol.Length == 0 ? number : $"{symbol} {number}";
    }

    public static string Date(DateOnly value) => value.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture);
}
