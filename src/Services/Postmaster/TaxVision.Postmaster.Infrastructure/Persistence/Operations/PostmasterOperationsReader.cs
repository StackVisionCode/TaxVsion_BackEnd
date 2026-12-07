using Microsoft.EntityFrameworkCore;
using TaxVision.Postmaster.Application.Feedback;
using TaxVision.Postmaster.Application.Operations;
using TaxVision.Postmaster.Domain.Sending;
using TaxVision.Postmaster.Domain.Suppression;

namespace TaxVision.Postmaster.Infrastructure.Persistence.Operations;

/// <summary>
/// V2-F8-L06: lectura de plataforma (cross-tenant, por eso <c>IgnoreQueryFilters</c>). Solo conteos y metadatos;
/// las direcciones salen enmascaradas con <see cref="EmailAddressMask"/>. Nunca asunto, cuerpo ni diagnóstico.
/// </summary>
public sealed class PostmasterOperationsReader(PostmasterDbContext db) : IPostmasterOperationsReader
{
    private static readonly DeliveryOutcome[] ProblemOutcomes =
    [
        DeliveryOutcome.HardBounced,
        DeliveryOutcome.SoftBounced,
        DeliveryOutcome.Rejected,
        DeliveryOutcome.Complained,
    ];

    public async Task<DeliveryHealthOverview> GetDeliveryHealthAsync(
        DateTime fromUtc,
        DateTime toUtc,
        int top,
        CancellationToken ct
    )
    {
        var messages = db.SentMessages.IgnoreQueryFilters().AsNoTracking();
        var window = messages.Where(m => m.QueuedAtUtc >= fromUtc && m.QueuedAtUtc < toUtc);

        var messageCounts = await window
            .GroupBy(m => m.TenantId)
            .Select(g => new { TenantId = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.TenantId, x => x.Count, ct);

        // Sin confirmar: vigentes hasta que la reconciliación los resuelva.
        var unconfirmed = await messages
            .Where(m => m.Activity == SentMessageActivity.Unconfirmed)
            .GroupBy(m => m.TenantId)
            .Select(g => new { TenantId = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.TenantId, x => x.Count, ct);

        var recipients = await db
            .SentMessageRecipients.IgnoreQueryFilters()
            .AsNoTracking()
            .Where(r => window.Any(m => m.Id == r.SentMessageId))
            .GroupBy(r => r.TenantId)
            .Select(g => new
            {
                TenantId = g.Key,
                Recipients = g.Count(),
                Delivered = g.Count(r => r.Outcome == DeliveryOutcome.Delivered),
                SoftBounced = g.Count(r => r.Outcome == DeliveryOutcome.SoftBounced),
                HardBounced = g.Count(r => r.Outcome == DeliveryOutcome.HardBounced),
                Rejected = g.Count(r => r.Outcome == DeliveryOutcome.Rejected),
                Complained = g.Count(r => r.Outcome == DeliveryOutcome.Complained),
                SuppressedAtSend = g.Count(r => r.Status == RecipientStatus.Suppressed),
            })
            .ToDictionaryAsync(x => x.TenantId, ct);

        var suppressions = (
            await db
                .SuppressionListEntries.AsNoTracking()
                .GroupBy(e => new { e.TenantId, e.Reason })
                .Select(g => new
                {
                    g.Key.TenantId,
                    g.Key.Reason,
                    Count = g.Count(),
                })
                .ToListAsync(ct)
        ).GroupBy(x => x.TenantId).ToDictionary(g => g.Key, g => new SuppressionCounts(g.Where(x => x.Reason == SuppressionReason.HardBounce).Sum(x => x.Count), g.Where(x => x.Reason == SuppressionReason.Complaint).Sum(x => x.Count), g.Where(x => x.Reason == SuppressionReason.Manual).Sum(x => x.Count), g.Where(x => x.Reason == SuppressionReason.AbuseReport).Sum(x => x.Count)));

        var tenants = messageCounts
            .Keys.Concat(unconfirmed.Keys)
            .Concat(recipients.Keys)
            .Concat(suppressions.Keys)
            .Distinct()
            .Select(tenantId =>
            {
                var r = recipients.GetValueOrDefault(tenantId);
                var delivery = new DeliveryCounts(
                    messageCounts.GetValueOrDefault(tenantId),
                    r?.Recipients ?? 0,
                    r?.Delivered ?? 0,
                    r?.SoftBounced ?? 0,
                    r?.HardBounced ?? 0,
                    r?.Rejected ?? 0,
                    r?.Complained ?? 0,
                    r?.SuppressedAtSend ?? 0,
                    unconfirmed.GetValueOrDefault(tenantId)
                );
                return new TenantDeliveryHealth(
                    tenantId,
                    delivery,
                    suppressions.GetValueOrDefault(tenantId) ?? SuppressionCounts.Empty
                );
            })
            .ToList();

        return new DeliveryHealthOverview(
            fromUtc,
            toUtc,
            Sum(tenants.Select(t => t.Delivery)),
            Sum(tenants.Select(t => t.Suppressions)),
            tenants
                .OrderByDescending(t => Attention(t.Delivery))
                .ThenByDescending(t => t.Suppressions.HardBounce + t.Suppressions.Complaint)
                .ThenBy(t => t.TenantId)
                .Take(top)
                .ToList()
        );
    }

    public async Task<TenantBounceSummary> GetTenantBouncesAsync(
        Guid tenantId,
        DateTime fromUtc,
        DateTime toUtc,
        int take,
        CancellationToken ct
    )
    {
        var window = db
            .SentMessages.IgnoreQueryFilters()
            .AsNoTracking()
            .Where(m => m.TenantId == tenantId && m.QueuedAtUtc >= fromUtc && m.QueuedAtUtc < toUtc);

        var problems = db
            .SentMessageRecipients.IgnoreQueryFilters()
            .AsNoTracking()
            .Where(r => r.TenantId == tenantId && r.Outcome != null && ProblemOutcomes.Contains(r.Outcome.Value))
            .Join(
                window,
                r => r.SentMessageId,
                m => m.Id,
                (r, m) =>
                    new
                    {
                        r.SentMessageId,
                        r.Address,
                        Outcome = r.Outcome!.Value,
                        r.OutcomeAtUtc,
                        m.Stream,
                        m.TemplateKey,
                    }
            );

        var counts = await problems
            .GroupBy(p => p.Outcome)
            .Select(g => new { Outcome = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.Outcome, x => x.Count, ct);

        var recent = await problems.OrderByDescending(p => p.OutcomeAtUtc).Take(take).ToListAsync(ct);

        return new TenantBounceSummary(
            tenantId,
            fromUtc,
            toUtc,
            counts.GetValueOrDefault(DeliveryOutcome.HardBounced),
            counts.GetValueOrDefault(DeliveryOutcome.SoftBounced),
            counts.GetValueOrDefault(DeliveryOutcome.Rejected),
            counts.GetValueOrDefault(DeliveryOutcome.Complained),
            recent
                .Select(p => new BounceEntry(
                    p.SentMessageId,
                    EmailAddressMask.Mask(p.Address),
                    p.Outcome.ToString(),
                    p.OutcomeAtUtc,
                    p.Stream.ToString(),
                    p.TemplateKey
                ))
                .ToList()
        );
    }

    public async Task<IReadOnlyList<SuppressionEntrySummary>> ListTenantSuppressionsAsync(
        Guid tenantId,
        SuppressionReason? reason,
        int page,
        int pageSize,
        CancellationToken ct
    )
    {
        var query = db.SuppressionListEntries.AsNoTracking().Where(e => e.TenantId == tenantId);
        if (reason is { } filter)
            query = query.Where(e => e.Reason == filter);

        var rows = await query
            .OrderByDescending(e => e.AddedAtUtc)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .Select(e => new
            {
                e.Id,
                e.EmailAddress,
                e.Reason,
                e.AddedAtUtc,
                e.AddedByUserId,
            })
            .ToListAsync(ct);

        return rows.Select(e => new SuppressionEntrySummary(
                e.Id,
                EmailAddressMask.Mask(e.EmailAddress),
                e.Reason.ToString(),
                e.AddedAtUtc,
                e.AddedByUserId is null,
                e.Reason == SuppressionReason.HardBounce
            ))
            .ToList();
    }

    public async Task<IReadOnlyList<SystemEmailProviderView>> ListSystemProvidersAsync(CancellationToken ct)
    {
        // Pocas filas: se mapea en memoria para no proyectar la columna cifrada en la consulta.
        var providers = await db.SystemEmailProviders.AsNoTracking().OrderBy(p => p.ProviderCode).ToListAsync(ct);
        return providers
            .Select(p => new SystemEmailProviderView(
                p.ProviderCode,
                p.DisplayName,
                p.ProviderType.ToString(),
                p.Host,
                p.Port,
                p.UseTls,
                p.FromAddressDefault,
                p.FromDisplayNameDefault,
                p.RateLimitPerMinute,
                p.BulkRateLimitPerMinute,
                p.Enabled,
                p.PasswordCipher is not null,
                p.CreatedAtUtc,
                p.UpdatedAtUtc
            ))
            .ToList();
    }

    public async Task<SystemEmailProviderDetail?> GetSystemProviderAsync(string providerCode, CancellationToken ct)
    {
        var p = await db
            .SystemEmailProviders.AsNoTracking()
            .FirstOrDefaultAsync(x => x.ProviderCode == providerCode, ct);
        // Se mapea en memoria: el cifrado nunca sale de aquí.
        return p is null
            ? null
            : new SystemEmailProviderDetail(
                p.ProviderCode,
                p.DisplayName,
                p.ProviderType.ToString(),
                p.Host,
                p.Port,
                p.UseTls,
                p.FromAddressDefault,
                p.FromDisplayNameDefault,
                p.RateLimitPerMinute,
                p.BulkRateLimitPerMinute,
                p.Enabled,
                p.PasswordCipher is not null,
                SmtpUsernameMask.Mask(p.Username),
                p.ActivityApiKeyCipher is not null,
                p.ActivityApiKeyHint,
                p.CreatedAtUtc,
                p.UpdatedAtUtc
            );
    }

    private static int Attention(DeliveryCounts c) =>
        c.HardBounced + c.SoftBounced + c.Rejected + c.Complained + c.Unconfirmed;

    private static DeliveryCounts Sum(IEnumerable<DeliveryCounts> all) =>
        all.Aggregate(
            DeliveryCounts.Empty,
            (a, b) =>
                new(
                    a.Messages + b.Messages,
                    a.Recipients + b.Recipients,
                    a.Delivered + b.Delivered,
                    a.SoftBounced + b.SoftBounced,
                    a.HardBounced + b.HardBounced,
                    a.Rejected + b.Rejected,
                    a.Complained + b.Complained,
                    a.SuppressedAtSend + b.SuppressedAtSend,
                    a.Unconfirmed + b.Unconfirmed
                )
        );

    private static SuppressionCounts Sum(IEnumerable<SuppressionCounts> all) =>
        all.Aggregate(
            SuppressionCounts.Empty,
            (a, b) =>
                new(
                    a.HardBounce + b.HardBounce,
                    a.Complaint + b.Complaint,
                    a.Manual + b.Manual,
                    a.AbuseReport + b.AbuseReport
                )
        );
}
