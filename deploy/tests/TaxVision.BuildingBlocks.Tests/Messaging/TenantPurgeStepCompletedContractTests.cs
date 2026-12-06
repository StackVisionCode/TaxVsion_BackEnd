using System.Text.Json;
using BuildingBlocks.Messaging.TenantIntegrationEvents;
using Xunit;

namespace TaxVision.BuildingBlocks.Tests.Messaging;

/// <summary>
/// V2-F5-L11: el acuse de purga que publica Communication (Node) se lee como el contrato .NET. El fixture es el
/// mismo que valida <c>tenant-purge-consumers.test.ts</c> contra lo que Node escribe en el outbox.
/// </summary>
public sealed class TenantPurgeStepCompletedContractTests
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    [Fact]
    public void Node_payload_maps_to_the_dotnet_contract()
    {
        var evt = JsonSerializer.Deserialize<TenantPurgeStepCompletedIntegrationEvent>(ReadFixture(), Json);

        Assert.NotNull(evt);
        var tenantId = Guid.Parse("4c12d117-766d-479c-a7ce-dfb779a1829b");
        Assert.Equal(Guid.Parse("5d7c1f0e-1111-4a2b-9c3d-000000000001"), evt.EventId);
        Assert.Equal(tenantId, evt.TenantId);
        Assert.Equal("corr-purge", evt.CorrelationId);
        Assert.Equal(tenantId, evt.PurgedTenantId);
        Assert.Equal(Guid.Parse("9b0d2c4e-2222-4b3c-8d4e-000000000002"), evt.PurgeRunId);
        Assert.Equal("Communication", evt.Service);
        Assert.Equal(new DateTime(2026, 12, 4, 15, 3, 35, 123, DateTimeKind.Utc), evt.CompletedAtUtc);
        Assert.Equal(42, evt.DeletedRecords);
        Assert.Equal(0, evt.DeletedFiles);
        Assert.Equal([TenantPurgeLegalExceptions.OfficeAuditRecords], evt.RetainedLegalExceptions);
    }

    private static string ReadFixture()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "TaxVision.slnx")))
            directory = directory.Parent;

        Assert.NotNull(directory);
        return File.ReadAllText(
            Path.Combine(
                directory!.FullName,
                "src",
                "Services",
                "Communication",
                "tests",
                "fixtures",
                "tenant.purge_step_completed.v1.json"
            )
        );
    }
}
