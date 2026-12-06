using BuildingBlocks.Common;
using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Tenancy;
using Microsoft.Extensions.Options;
using TaxVision.Auth.Application.Abstractions;
using TaxVision.Auth.Domain.Platform;

namespace TaxVision.Auth.Tests.Application;

/// <summary>Piezas de prueba de la consulta de auditoría (V2-F2-L03).</summary>
internal static class PlatformAuditTestKit
{
    public static IOptions<PlatformAuditOptions> AuditOn => Options.Create(new PlatformAuditOptions { Enabled = true });

    public static PlatformAuditEntry Entry(
        Guid? operatorUserId = null,
        string action = "platform.operator.invited",
        string? reason = null,
        DateTime? occurredAtUtc = null
    )
    {
        var at = occurredAtUtc ?? new DateTime(2026, 11, 20, 15, 0, 0, DateTimeKind.Utc);
        return PlatformAuditEntry
            .Record(
                Guid.NewGuid(),
                operatorUserId ?? Guid.NewGuid(),
                action,
                "Invitation",
                Guid.NewGuid().ToString(),
                Guid.NewGuid(),
                "Succeeded",
                reason,
                null,
                null,
                null,
                false,
                "10.0.0.x",
                "Auth",
                "trace-1",
                at,
                at
            )
            .Value;
    }

    public static PlatformAuditEntry SystemEntry() => Entry(operatorUserId: PlatformTenant.Id);

    /// <summary>Lector en memoria que anota lo que le pidieron.</summary>
    public sealed class RecordingReader(params PlatformAuditEntry[] entries) : IPlatformAuditReader
    {
        public PlatformAuditFilter? Filter { get; private set; }
        public (int Page, int Size) Requested { get; private set; }
        public int? Take { get; private set; }

        public Task<PagedResult<PlatformAuditEntry>> ListAsync(
            PlatformAuditFilter filter,
            int page,
            int size,
            CancellationToken ct
        )
        {
            Filter = filter;
            Requested = (page, size);
            return Task.FromResult(new PagedResult<PlatformAuditEntry>(entries, page, size, entries.Length));
        }

        public Task<IReadOnlyList<PlatformAuditEntry>> ExportAsync(
            PlatformAuditFilter filter,
            int take,
            CancellationToken ct
        )
        {
            Filter = filter;
            Take = take;
            return Task.FromResult<IReadOnlyList<PlatformAuditEntry>>(entries.Take(take).ToList());
        }
    }
}
