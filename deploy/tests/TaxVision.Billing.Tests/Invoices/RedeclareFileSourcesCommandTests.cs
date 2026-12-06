using Microsoft.Extensions.Logging.Abstractions;
using TaxVision.Billing.Application.Invoices.RedeclareFileSources;
using Xunit;

namespace TaxVision.Billing.Tests.Invoices;

/// <summary>La reposición valida oficina y motivo antes de tocar datos (sin lector ni publicador: si los usara, fallaría).</summary>
public sealed class RedeclareFileSourcesCommandTests
{
    private const string Reason = "Backfill after the storage migration";

    [Fact]
    public async Task Empty_tenant_is_rejected()
    {
        var result = await RedeclareFileSourcesHandler.Handle(
            new RedeclareFileSourcesCommand(Guid.Empty, true, Reason),
            null!,
            null!,
            null!,
            TimeProvider.System,
            null!,
            NullLogger<RedeclareFileSourcesCommand>.Instance,
            CancellationToken.None
        );

        Assert.True(result.IsFailure);
        Assert.Equal("Validation.Failed", result.Error.Code);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("too short")]
    public async Task Missing_reason_is_rejected(string? reason)
    {
        var result = await RedeclareFileSourcesHandler.Handle(
            new RedeclareFileSourcesCommand(Guid.NewGuid(), true, reason!),
            null!,
            null!,
            null!,
            TimeProvider.System,
            null!,
            NullLogger<RedeclareFileSourcesCommand>.Instance,
            CancellationToken.None
        );

        Assert.True(result.IsFailure);
        Assert.Equal("Validation.Failed", result.Error.Code);
    }
}
