using TaxVision.FinancialInsights.Domain.Imports;

namespace TaxVision.FinancialInsights.Tests.Domain;

public sealed class FinancialInsightsErrorsTests
{
    [Fact]
    public void FileNotEligible_keeps_the_message_and_sends_the_file_id()
    {
        var fileId = Guid.Parse("0f1e2d3c-4b5a-6978-8796-a5b4c3d2e1f0");

        var error = FinancialInsightsErrors.FileNotEligible(fileId);

        Assert.Equal(
            "File 0f1e2d3c-4b5a-6978-8796-a5b4c3d2e1f0 is not eligible. Confirm its scan status, type, owner and 25 MB limit.",
            error.Message
        );
        Assert.Equal(fileId, error.Params?["fileId"]);
    }
}
