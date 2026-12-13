using BuildingBlocks.Tenancy;
using Microsoft.EntityFrameworkCore;
using TaxVision.Auth.Application.Platform.Queries;
using TaxVision.Auth.Domain.Platform;
using TaxVision.Auth.Infrastructure.Persistence;
using TaxVision.Auth.Infrastructure.Persistence.Repositories;

namespace TaxVision.Auth.Tests.Infrastructure;

/// <summary>De un archivo reportado o bloqueado como prueba, la oficina no ve nada: ni sus vistas previas.</summary>
public sealed class OfficeAccessVisibilityTests
{
    private const string Previewed = "cloudstorage.moderation.previewed";
    private static readonly Guid Office = Guid.NewGuid();

    [Theory]
    [InlineData("cloudstorage.moderation.reported")]
    [InlineData("cloudstorage.moderation.ncmec_reported")]
    [InlineData("cloudstorage.moderation.evidence_blocked")]
    public async Task Previews_of_a_held_file_are_hidden_from_its_office(string hiddenAction)
    {
        await using var db = NewContext();
        db.AddRange(
            Entry(Previewed, "held", minute: 1),
            Entry(hiddenAction, "held", minute: 2),
            Entry(Previewed, "held", minute: 3),
            Entry(Previewed, "normal", minute: 4)
        );
        await db.SaveChangesAsync();

        var result = await ListTaxOffixAccessHandler.Handle(
            new ListTaxOffixAccessQuery(Office),
            new PlatformAuditReader(db),
            CancellationToken.None
        );

        var row = Assert.Single(result.Value.Items);
        Assert.Equal(At(4), row.OccurredAtUtc);
        Assert.Equal(1, result.Value.TotalCount);
    }

    private static DateTime At(int minute) => new(2026, 12, 12, 15, minute, 0, DateTimeKind.Utc);

    private static PlatformAuditEntry Entry(string action, string fileId, int minute) =>
        PlatformAuditEntry
            .Record(
                Guid.NewGuid(),
                Guid.NewGuid(),
                action,
                "File",
                fileId,
                Office,
                "Succeeded",
                null,
                null,
                null,
                null,
                true,
                null,
                "CloudStorage",
                null,
                At(minute),
                At(minute)
            )
            .Value;

    private static AuthDbContext NewContext() =>
        new(
            new DbContextOptionsBuilder<AuthDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString("N")).Options,
            new NoTenantContext()
        );

    private sealed class NoTenantContext : ITenantContext
    {
        public Guid TenantId => Guid.Empty;
        public bool HasTenant => false;

        public void SetTenant(Guid tenantId) { }
    }
}
