using EasyCob.Core.Modules.Billing;
using EasyCob.Core.Modules.Messaging;

namespace EasyCob.IntegrationTests;

public sealed class TemplateRendererTests
{
    [Fact]
    public void Validate_UnknownField_ReturnsError()
    {
        Assert.NotNull(TemplateRenderer.Validate(["cliente.cpf"], null));
    }

    [Fact]
    public void Validate_NullField_ReturnsError()
    {
        Assert.NotNull(TemplateRenderer.Validate([null!], null));
        Assert.NotNull(TemplateRenderer.Validate(["cliente.nome", " "], null));
    }

    [Fact]
    public void Validate_ZeroPlaceholder_ReturnsError()
    {
        Assert.NotNull(TemplateRenderer.Validate(["cliente.nome"], "{{0}} {{1}}"));
        Assert.NotNull(TemplateRenderer.Validate([], "{{0}}"));
    }

    [Fact]
    public void Validate_GapInPlaceholders_ReturnsError()
    {
        Assert.NotNull(TemplateRenderer.Validate(["cliente.nome", "parcela.valor", "parcela.numero"], "{{1}} {{3}}"));
        Assert.NotNull(TemplateRenderer.Validate(["cliente.nome", "parcela.valor", "parcela.numero"], "{{1}} {{1}} {{3}}"));
    }

    [Fact]
    public void Validate_ElevenFields_ReturnsError()
    {
        var parameters = Enumerable.Repeat("cliente.nome", 11).ToArray();
        Assert.NotNull(TemplateRenderer.Validate(parameters, null));
    }

    [Fact]
    public void Validate_PreviewPlaceholderCountMismatch_ReturnsError()
    {
        Assert.NotNull(TemplateRenderer.Validate(["cliente.nome", "parcela.valor"], "Olá {{1}}"));
    }

    [Fact]
    public void Validate_MatchingFieldsAndPreview_ReturnsNull()
    {
        Assert.Null(TemplateRenderer.Validate(["cliente.nome", "parcela.valor"], "Olá {{1}}, {{2}}"));
        Assert.Null(TemplateRenderer.Validate([], "   "));
    }

    [Fact]
    public void Validate_OverflowingPlaceholderIndex_ReturnsError()
    {
        Assert.NotNull(TemplateRenderer.Validate(["cliente.nome"], "{{99999999999}}"));
    }

    [Fact]
    public void Preview_OverflowingPlaceholderIndex_LeavesPlaceholder()
    {
        Assert.Equal("{{99999999999}} Maria", TemplateRenderer.Preview("{{99999999999}} {{1}}", ["Maria"]));
    }

    [Fact]
    public void Render_MappedFields_ReturnsValuesInOrder()
    {
        var values = new Dictionary<string, string>
        {
            ["cliente.nome"] = "Maria",
            ["parcela.valor"] = "R$ 200,00"
        };

        var result = TemplateRenderer.Render(["cliente.nome", "parcela.valor"], values);

        Assert.Equal(["Maria", "R$ 200,00"], result);
    }

    [Fact]
    public void Render_ValueWithNewlinesAndSpaces_IsNormalized()
    {
        // A Meta rejeita parâmetros de texto com quebra de linha, tab ou mais de 4 espaços seguidos.
        var values = new Dictionary<string, string>
        {
            ["cliente.nome"] = "  Maria\r\nSouza\tLtda      ME \n",
            ["cobranca.descricao"] = "Mensalidade\n\nnovembro"
        };

        var result = TemplateRenderer.Render(["cliente.nome", "cobranca.descricao"], values);

        Assert.Equal(["Maria Souza Ltda ME", "Mensalidade novembro"], result);
    }

    [Fact]
    public void Preview_FillsPlaceholders()
    {
        var result = TemplateRenderer.Preview("Olá {{1}}, valor {{2}}", ["Maria", "R$ 200,00"]);

        Assert.Equal("Olá Maria, valor R$ 200,00", result);
    }

    [Fact]
    public void Money_Brl_UsesPtBrFormat()
    {
        Assert.Equal("R$ 1.250,00", TemplateRenderer.Money(1250m, "BRL"));
    }

    [Fact]
    public void Money_Usd_UsesPtBrFormat()
    {
        Assert.Equal("US$ 10,00", TemplateRenderer.Money(10m, "USD"));
    }

    [Fact]
    public void Date_FormatsDayMonthYear()
    {
        Assert.Equal("05/03/2026", TemplateRenderer.Date(new DateOnly(2026, 3, 5)));
    }

    [Fact]
    public void IsSettled_PartialPaymentBelowFirst_ReturnsFalse()
    {
        Assert.False(InstallmentSchedule.IsSettled([200m, 200m, 200m], 1, 150m));
    }

    [Fact]
    public void IsSettled_CoversTwo_ReturnsTrueForSecond()
    {
        Assert.True(InstallmentSchedule.IsSettled([200m, 200m, 200m], 2, 400m));
    }
}
