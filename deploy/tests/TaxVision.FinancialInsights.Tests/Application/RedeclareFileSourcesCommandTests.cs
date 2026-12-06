using Microsoft.Extensions.Logging.Abstractions;
using TaxVision.FinancialInsights.Application.Imports.Commands;
using Xunit;

namespace TaxVision.FinancialInsights.Tests.Application;

/// <summary>La reposición valida oficina y motivo antes de tocar datos (sin repositorio: si lo usara, fallaría).</summary>
public sealed class RedeclareFileSourcesCommandTests
{
    [Fact]
    public async Task Empty_tenant_is_rejected()
    {
        var result = await RedeclareFileSourcesHandler.Handle(
            new RedeclareFileSourcesCommand(Guid.Empty, true, "Backfill after the storage migration"),
            null!,
            null!,
            null!,
            null!,
            NullLogger<RedeclareFileSourcesCommand>.Instance,
            CancellationToken.None
        );

        Assert.Equal("Validation.Failed", result.Error.Code);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("too short")]
    public async Task Missing_reason_is_rejected(string? reason)
    {
        var result = await RedeclareFileSourcesHandler.Handle(
            new RedeclareFileSourcesCommand(Guid.NewGuid(), true, reason!),
            null!,
            null!,
            null!,
            null!,
            NullLogger<RedeclareFileSourcesCommand>.Instance,
            CancellationToken.None
        );

        Assert.Equal("Validation.Failed", result.Error.Code);
    }
}
