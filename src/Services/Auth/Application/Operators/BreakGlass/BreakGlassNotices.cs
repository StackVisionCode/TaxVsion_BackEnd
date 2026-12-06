using System.Text.Json;
using BuildingBlocks.Messaging.AuthIntegrationEvents;
using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Tenancy;
using TaxVision.Auth.Application.Platform;
using TaxVision.Auth.Domain.Users;
using Wolverine;

namespace TaxVision.Auth.Application.Operators.BreakGlass;

/// <summary>Registro del operador y avisos de seguridad de la cuenta de emergencia (SEC-04).</summary>
public static class BreakGlassNotices
{
    public const string CreatedAction = "operator.break_glass.created";
    public const string ReactivatedAction = "operator.break_glass.reactivated";
    public const string ExpiredAction = "operator.break_glass.expired";
    public const string ReviewedAction = "operator.break_glass.reviewed";
    public const string ReviewOverdueAction = "operator.break_glass.review_overdue";

    // Motivos fijos de las acciones del sistema (la auditoría pide 10 a 500 caracteres).
    public const string ActivationReason = "Emergency access turned on by deployment configuration.";
    public const string ExpiryReason = "Emergency access reached its expiry time.";
    public const string ReviewOverdueReason = "Emergency access was not reviewed within 24 hours.";

    public static object Snapshot(User account) =>
        new
        {
            isActive = account.IsActive,
            activatedAtUtc = account.BreakGlassActivatedAtUtc,
            expiresAtUtc = account.BreakGlassExpiresAtUtc,
            reviewedAtUtc = account.BreakGlassReviewedAtUtc,
            reviewedByUserId = account.BreakGlassReviewedByUserId,
        };

    /// <summary>Acción del sistema: queda a nombre de la propia cuenta, que es el único operador involucrado.</summary>
    public static PlatformOperatorActionRecordedIntegrationEvent? SystemRecord(
        PlatformAuditOptions options,
        User account,
        string action,
        string reason,
        string correlationId
    )
    {
        var built = PlatformOperatorAudit.BuildFor(
            options,
            account.Id,
            null,
            AuthOperatorAudit.SourceService,
            new PlatformOperatorAction(action, AuthOperatorAudit.UserResource, account.Id.ToString())
            {
                TargetTenantId = PlatformTenant.Id,
                Reason = reason,
                After = Snapshot(account),
                CorrelationId = correlationId,
            }
        );
        // Motivo fijo y foto sin datos sensibles: un fallo aquí es un error de programación.
        return built.IsSuccess ? built.Value : throw new InvalidOperationException(built.Error.Message);
    }

    /// <summary>Un aviso por destinatario, en la app y por correo (Notification).</summary>
    public static async Task AlertAsync(
        IMessageBus bus,
        IEnumerable<Guid> recipients,
        string alertType,
        Guid accountId,
        string correlationId
    )
    {
        var details = JsonSerializer.Serialize(new { breakGlassUserId = accountId });
        foreach (var recipient in recipients.Distinct())
            await bus.PublishAsync(
                new SecurityAlertIntegrationEvent
                {
                    TenantId = PlatformTenant.Id,
                    UserId = recipient,
                    AlertType = alertType,
                    DetailsJson = details,
                    CorrelationId = correlationId,
                }
            );
    }
}
