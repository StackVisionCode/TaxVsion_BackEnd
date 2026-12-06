using Microsoft.Extensions.Logging.Abstractions;
using TaxVision.Correspondence.Application.Ingest;
using Xunit;

namespace TaxVision.Correspondence.Tests.Ingest;

/// <summary>La reparación de hilos valida oficina y motivo antes de tocar correos (sin repositorio: si lo usara, fallaría).</summary>
public sealed class RepairCrossCustomerThreadsCommandTests
{
    [Fact]
    public async Task Empty_tenant_is_rejected()
    {
        var result = await RepairCrossCustomerThreadsHandler.Handle(
            new RepairCrossCustomerThreadsCommand(Guid.Empty, true, "Fix the threads mixed in March"),
            null!,
            null!,
            NullLogger<RepairCrossCustomerThreadsCommand>.Instance,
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
        var result = await RepairCrossCustomerThreadsHandler.Handle(
            new RepairCrossCustomerThreadsCommand(Guid.NewGuid(), true, reason!),
            null!,
            null!,
            NullLogger<RepairCrossCustomerThreadsCommand>.Instance,
            CancellationToken.None
        );

        Assert.Equal("Validation.Failed", result.Error.Code);
    }
}
