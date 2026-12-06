using BuildingBlocks.Tenancy;
using Microsoft.EntityFrameworkCore;
using TaxVision.Postmaster.Domain.Sending;
using TaxVision.Postmaster.Domain.Suppression;
using TaxVision.Postmaster.Domain.ValueObjects;
using TaxVision.Postmaster.Infrastructure.Persistence;

namespace TaxVision.Postmaster.Tests.Operations;

/// <summary>Base EF InMemory y datos de correo para las consultas de operación de plataforma.</summary>
internal static class OperationsTestData
{
    public static readonly DateTime Now = new(2026, 12, 4, 12, 0, 0, DateTimeKind.Utc);

    public static TimeProvider Clock { get; } = new FixedClock(Now);

    private sealed class FixedClock(DateTime utcNow) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(utcNow, TimeSpan.Zero);
    }

    private sealed class NoTenantContext : ITenantContext
    {
        public Guid TenantId => Guid.Empty;
        public bool HasTenant => false;

        public void SetTenant(Guid tenantId) { }
    }

    public static PostmasterDbContext NewDb() =>
        new(
            new DbContextOptionsBuilder<PostmasterDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options,
            new NoTenantContext()
        );

    /// <summary>Un correo enviado a <paramref name="recipient"/> con el resultado que contó el proveedor.</summary>
    public static async Task<SentMessage> SentAsync(
        PostmasterDbContext db,
        Guid tenantId,
        string recipient,
        DeliveryOutcome? outcome = null,
        DateTime? queuedAt = null,
        string subject = "Your 2025 return is ready"
    )
    {
        var at = queuedAt ?? Now.AddDays(-1);
        var message = SentMessage
            .Queue(
                tenantId,
                Guid.NewGuid().ToString("N"),
                subject,
                "no-reply@taxoffix.com",
                EmailStream.Transactional,
                "system-smtp",
                null,
                null,
                null,
                null,
                "invoice.paid",
                at
            )
            .Value;
        var added = message.AddRecipient(recipient, RecipientType.To, "Jane Customer").Value;
        message.MarkAsSending();
        message.MarkAsSent("id", at);
        if (outcome is { } value)
            message.ApplyDeliveryFeedback(
                added.Id,
                DeliveryFeedback
                    .ForOutcome(
                        value,
                        at.AddMinutes(1),
                        FeedbackSource.Smtp2Go,
                        Guid.NewGuid().ToString("N"),
                        $"550 5.1.1 <{recipient}>: user unknown"
                    )
                    .Value,
                null
            );
        await db.SentMessages.AddAsync(message);
        await db.SaveChangesAsync();
        return message;
    }

    /// <summary>Se llamó al proveedor y no se supo el resultado: queda «sin confirmar».</summary>
    public static async Task UnconfirmedAsync(PostmasterDbContext db, Guid tenantId, string recipient)
    {
        var message = SentMessage
            .Queue(
                tenantId,
                Guid.NewGuid().ToString("N"),
                "Reminder",
                "no-reply@taxoffix.com",
                EmailStream.Transactional,
                "system-smtp",
                null,
                null,
                null,
                null,
                null,
                Now.AddHours(-2)
            )
            .Value;
        message.AddRecipient(recipient, RecipientType.To, null);
        message.MarkAsSending();
        message.MarkOutcomeUnknown("timeout", Now.AddHours(-2));
        await db.SentMessages.AddAsync(message);
        await db.SaveChangesAsync();
    }

    public static async Task<SuppressionListEntry> SuppressedAsync(
        PostmasterDbContext db,
        Guid tenantId,
        string address,
        SuppressionReason reason
    )
    {
        var entry = SuppressionListEntry.Create(tenantId, address, reason, null, "auto", Now.AddDays(-3)).Value;
        await db.SuppressionListEntries.AddAsync(entry);
        await db.SaveChangesAsync();
        return entry;
    }
}
