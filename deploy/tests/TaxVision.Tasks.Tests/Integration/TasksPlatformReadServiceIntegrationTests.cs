using BuildingBlocks.Tenancy;
using Microsoft.EntityFrameworkCore;
using TaxVision.Tasks.Application.Platform;
using TaxVision.Tasks.ClientForms.Application.Requests.Commands;
using TaxVision.Tasks.ClientForms.Domain.Audit;
using TaxVision.Tasks.Infrastructure.Persistence;
using Xunit;

namespace TaxVision.Tasks.Tests.Integration;

/// <summary>
/// V2-F5-L06 en SQL Server: los conteos agrupados (con la papelera aparte) y la auditoría de revelados traducen, y la
/// proyección no saca IP, navegador ni detalles.
/// </summary>
public sealed class TasksPlatformReadServiceIntegrationTests
{
    private static readonly DateTime At = new(2026, 12, 1, 15, 0, 0, DateTimeKind.Utc);

    [Fact]
    public async Task Summary_and_reveal_audit_translate_to_sql()
    {
        var office = Guid.NewGuid();
        var requestId = Guid.NewGuid();
        var actor = Guid.NewGuid();
        await using (var seed = CreateContext())
        {
            seed.FormAuditEntries.Add(
                FormAuditEntry.Create(
                    office,
                    Guid.NewGuid(),
                    requestId,
                    RevealFormSensitiveAnswerHandler.Action,
                    "granted",
                    actor,
                    "staff",
                    null,
                    null,
                    "203.0.113.7",
                    "Mozilla/5.0",
                    "corr",
                    "{\"kind\":\"Ssn\"}",
                    At
                )
            );
            await seed.SaveChangesAsync();
        }

        await using var db = CreateContext();
        var reader = new TasksPlatformReadService(db);
        var summary = await reader.GetTenantSummaryAsync(office, default);
        var audit = await reader.ListRevealAuditAsync(office, 1, 50, default);

        Assert.Equal(new TasksTenantSummaryResponse(0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0), summary);
        Assert.Equal(new FormRevealAuditEntryResponse(requestId, actor, "granted", At), Assert.Single(audit.Items));
    }

    private static TasksDbContext CreateContext() =>
        new(
            new DbContextOptionsBuilder<TasksDbContext>()
                .UseSqlServer(TasksIntegrationDatabase.ConnectionString)
                .Options,
            new OperatorTenant()
        );

    // Token del operador: el filtro ambiental no ve la oficina.
    private sealed class OperatorTenant : ITenantContext
    {
        public Guid TenantId => PlatformTenant.Id;
        public bool HasTenant => true;

        public void SetTenant(Guid tenantId) { }
    }
}
