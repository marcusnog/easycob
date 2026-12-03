using EasyCob.Core.Modules.Customers;

namespace EasyCob.IntegrationTests;

public sealed class DocumentRulesTests
{
    [Theory]
    [InlineData("529.982.247-25", true)]
    [InlineData("11.222.333/0001-81", true)]
    [InlineData("111.111.111-11", false)]
    [InlineData("529.982.247-24", false)]
    [InlineData("abc52998224725", false)]
    public void Document_NormalizedDigits_RequireValidCheckDigits(string value, bool valid)
    {
        Assert.Equal(valid, DocumentRules.IsValid(DocumentRules.Normalize(value)));
    }

    [Theory]
    [InlineData("(11) 99999-8888", "+5511999998888")]
    [InlineData("+55 11 99999-8888", "+5511999998888")]
    [InlineData("abc11999998888", null)]
    [InlineData("+0000000000", null)]
    public void Phone_Normalization_RequiresE164Shape(string value, string? expected)
    {
        Assert.Equal(expected, PhoneRules.Normalize(value));
    }
}
