using BuildingBlocks.Messaging.AuthIntegrationEvents;
using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Tenancy;
using TaxVision.Auth.Application.Abstractions;
using TaxVision.Auth.Application.Common;
using TaxVision.Auth.Application.Credentials.Commands;
using TaxVision.Auth.Application.Sessions;
using TaxVision.Auth.Domain.Audit;
using TaxVision.Auth.Domain.Credentials;
using Wolverine;

namespace TaxVision.Auth.Application.Operators.BreakGlass;

/// <summary>
/// Pasos del job de la cuenta de emergencia, una cuenta por unidad. Lo publicado va por el outbox de la unidad y
/// sale solo si la unidad confirma. Devuelven <c>false</c> si no había nada que hacer.
/// </summary>
public static class BreakGlassSweep
{
    public const string SessionEndReason = "break_glass_expired";

    /// <summary>
    /// Vence la cuenta aunque no quede ningún Owner (no pasa por la guardia del último Owner). Corta sesiones,
    /// tokens y links de reset como la baja normal, y avisa a los operadores activos y a la cuenta.
    /// </summary>
    public static async Task<bool> ExpireAsync(
        Guid accountId,
        DateTime nowUtc,
        IUserRepository users,
        IBreakGlassAccounts accounts,
        SessionAccessCutoff accessCutoff,
        ICredentialTokenRepository credentials,
        IAuthAuditWriter audit,
        PlatformAuditOptions auditOptions,
        IMessageBus bus,
        string correlationId,
        CancellationToken ct
    )
    {
        var account = await users.GetByIdAsync(accountId, ct);
        if (account is null || account.ExpireBreakGlass(nowUtc).IsFailure)
            return false;

        var revokedSessions = await accessCutoff.ForUserAsync(account, SessionEndReason, ct);
        await PendingPasswordResets.RevokeAsync(
            credentials,
            account.Id,
            nowUtc,
            ResetRevocationReason.CancelledByOffice,
            null,
            ct
        );
        await audit.AddAsync(
            AuthAuditLog.Record(
                PlatformTenant.Id,
                null,
                AuthAuditAction.UserDeactivated,
                true,
                null,
                null,
                correlationId,
                targetType: "User",
                targetId: account.Id
            ),
            ct
        );
        var recipients = (await accounts.GetActiveOperatorIdsAsync(ct))
            .Where(id => id != account.Id)
            .Append(account.Id);
        var record = BreakGlassNotices.SystemRecord(
            auditOptions,
            account,
            BreakGlassNotices.ExpiredAction,
            BreakGlassNotices.ExpiryReason,
            correlationId
        );

        await bus.PublishAsync(
            new UserDeactivatedIntegrationEvent
            {
                TenantId = account.TenantId,
                UserId = account.Id,
                Email = account.Email,
                ActorType = account.ActorType.ToString(),
                CorrelationId = correlationId,
            }
        );
        if (revokedSessions > 0)
            await bus.PublishAsync(
                SessionEndedEvents.ForUser(account.TenantId, account.Id, null, SessionEndReason, nowUtc, correlationId)
            );
        if (record is not null)
            await bus.PublishAsync(record);
        await BreakGlassNotices.AlertAsync(
            bus,
            recipients,
            SecurityAlertType.BreakGlassExpired,
            account.Id,
            correlationId
        );
        return true;
    }

    /// <summary>Revisión vencida: una sola vez, a los operadores activos, con registro del operador.</summary>
    public static async Task<bool> NotifyReviewOverdueAsync(
        Guid accountId,
        DateTime nowUtc,
        IUserRepository users,
        IBreakGlassAccounts accounts,
        PlatformAuditOptions auditOptions,
        IMessageBus bus,
        string correlationId,
        CancellationToken ct
    )
    {
        var account = await users.GetByIdAsync(accountId, ct);
        if (account is null || account.MarkBreakGlassReviewOverdueNotified(nowUtc).IsFailure)
            return false;

        var recipients = (await accounts.GetActiveOperatorIdsAsync(ct)).Where(id => id != account.Id);
        var record = BreakGlassNotices.SystemRecord(
            auditOptions,
            account,
            BreakGlassNotices.ReviewOverdueAction,
            BreakGlassNotices.ReviewOverdueReason,
            correlationId
        );

        if (record is not null)
            await bus.PublishAsync(record);
        await BreakGlassNotices.AlertAsync(
            bus,
            recipients,
            SecurityAlertType.BreakGlassReviewOverdue,
            account.Id,
            correlationId
        );
        return true;
    }
}
