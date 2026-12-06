using System.Text.Json;
using TaxVision.Postmaster.Application.Operations;
using TaxVision.Postmaster.Domain.Suppression;
using TaxVision.Postmaster.Infrastructure.Persistence.Operations;

namespace TaxVision.Postmaster.Tests.Operations;

/// <summary>La lista de supresiones de la consola trae el id y el motivo para actuar, nunca la dirección completa.</summary>
public sealed class TenantSuppressionsQueryTests
{
    [Fact]
    public async Task Returns_the_id_and_reason_without_the_address()
    {
        await using var db = OperationsTestData.NewDb();
        var tenantId = Guid.NewGuid();
        var bounce = await OperationsTestData.SuppressedAsync(
            db,
            tenantId,
            "jane.doe@client-mail.com",
            SuppressionReason.HardBounce
        );
        var complaint = await OperationsTestData.SuppressedAsync(
            db,
            tenantId,
            "angry@client-mail.com",
            SuppressionReason.Complaint
        );

        var rows = await ListTenantSuppressionsHandler.Handle(
            new ListTenantSuppressionsQuery(tenantId),
            new PostmasterOperationsReader(db),
            CancellationToken.None
        );

        Assert.Equal(2, rows.Count);
        var bounceRow = Assert.Single(rows, r => r.Id == bounce.Id);
        Assert.Equal(("HardBounce", true), (bounceRow.Reason, bounceRow.LiftableByOperator));
        var complaintRow = Assert.Single(rows, r => r.Id == complaint.Id);
        Assert.Equal(("Complaint", false), (complaintRow.Reason, complaintRow.LiftableByOperator));
        var json = JsonSerializer.Serialize(rows);
        Assert.DoesNotContain("jane.doe", json);
        Assert.DoesNotContain("angry@", json);
    }

    [Fact]
    public void Each_entry_gets_its_own_id_and_keeps_it_when_suppressed_again()
    {
        var entry = SuppressionListEntry
            .Create(Guid.NewGuid(), "x@client-mail.com", SuppressionReason.HardBounce, null, null, DateTime.UtcNow)
            .Value;
        var other = SuppressionListEntry
            .Create(Guid.NewGuid(), "y@client-mail.com", SuppressionReason.HardBounce, null, null, DateTime.UtcNow)
            .Value;
        var id = entry.Id;

        entry.Reactivate(SuppressionReason.HardBounce, null, "again", DateTime.UtcNow);

        Assert.NotEqual(Guid.Empty, id);
        Assert.NotEqual(id, other.Id);
        Assert.Equal(id, entry.Id);
    }
}
