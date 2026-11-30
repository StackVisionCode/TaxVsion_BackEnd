using TaxVision.FinancialInsights.Application.Imports;

namespace TaxVision.FinancialInsights.Tests.Application;

public sealed class FinancialEntitlementsTests
{
    [Theory]
    [InlineData("1000", 1000)]
    [InlineData("0", 0)]
    [InlineData("unlimited", int.MaxValue)]
    [InlineData("Unlimited", int.MaxValue)]
    public void The_monthly_ai_documents_are_read_from_the_plan(string raw, int expected)
    {
        var values = new Dictionary<string, string> { [FinancialEntitlements.DocumentsPerMonthKey] = raw };

        Assert.Equal(expected, FinancialEntitlements.ParseDocumentsPerMonth(values));
    }

    [Theory]
    [InlineData("abc")]
    [InlineData("-1")]
    public void An_invalid_value_falls_back_to_the_platform_default(string raw)
    {
        var values = new Dictionary<string, string> { [FinancialEntitlements.DocumentsPerMonthKey] = raw };

        Assert.Null(FinancialEntitlements.ParseDocumentsPerMonth(values));
    }
}
