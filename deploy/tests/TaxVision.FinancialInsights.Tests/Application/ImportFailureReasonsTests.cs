using System.Text.Json;
using TaxVision.FinancialInsights.Application.Imports;
using TaxVision.FinancialInsights.Application.Platform;
using TaxVision.FinancialInsights.Domain.Imports;

namespace TaxVision.FinancialInsights.Tests.Application;

/// <summary>El motivo que sale del servicio no nombra al proveedor que analiza los estados de cuenta.</summary>
public sealed class ImportFailureReasonsTests
{
    [Theory]
    [InlineData("OpenAiRequestFailed", "AnalysisRequestFailed")]
    [InlineData("OpenAiIncomplete", "AnalysisIncomplete")]
    [InlineData("DocumentLimit", "DocumentLimit")]
    [InlineData(null, null)]
    public void Responses_never_name_the_analysis_provider(string? stored, string? expected)
    {
        var now = DateTime.UtcNow;
        var document = new ImportDocumentView(Guid.NewGuid(), Guid.NewGuid(), ImportDocumentStatus.Failed, stored, now);
        var statement = new CustomerStatementView(
            Guid.NewGuid(),
            Guid.NewGuid(),
            Guid.NewGuid(),
            ImportDocumentStatus.Failed,
            stored,
            now,
            now,
            default,
            0,
            null,
            null
        );

        Assert.Equal(expected, document.FailureReason);
        Assert.Equal(expected, statement.FailureReason);
        Assert.DoesNotContain("openai", JsonSerializer.Serialize(document), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("openai", JsonSerializer.Serialize(statement), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Operations_summary_does_not_name_it_either() =>
        Assert.Equal("AnalysisEmpty", new FinancialReasonCount("OpenAiEmpty", 1).Code);
}
