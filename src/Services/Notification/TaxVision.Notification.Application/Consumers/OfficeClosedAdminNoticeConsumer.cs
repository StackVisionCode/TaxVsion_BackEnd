using System.Security.Cryptography;
using System.Text;
using BuildingBlocks.Common;
using BuildingBlocks.Messaging;
using BuildingBlocks.Tenancy;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TaxVision.Notification.Application.Abstractions;
using TaxVision.Notification.Application.Common;
using TaxVision.Notification.Domain.Catalog;

namespace TaxVision.Notification.Application.Consumers;

/// <summary>
/// CP-08 (D-45): la oficina se cerró. Avisa por correo al dueño y a todos los administradores (<c>settings.manage</c>)
/// con el enlace a la pantalla de exportación de la oficina cerrada y la fecha hasta la que pueden exportar. Solo
/// correo: la oficina cerrada no tiene campana. Suspender, reactivar o un cierre sin ventana no avisan. El id del aviso
/// sale de la oficina y la ventana, así que re-anunciar el mismo cierre no repite el correo.
/// </summary>
public static class OfficeClosedAdminNoticeConsumer
{
    public const string EmailEventKey = "tenant.office_closed.v1";

    /// <summary>Pantalla del CRM donde un administrador exporta los datos de la oficina cerrada.</summary>
    public const string ExportPath = "/blocked/closed-office";

    private const string ClosedStatus = "Closed";
    private const string SourceEventType = "BuildingBlocks.Messaging.TenantStatusChangedIntegrationEvent";

    public static async Task Handle(
        TenantStatusChangedIntegrationEvent evt,
        NotificationDispatcher dispatcher,
        IRecipientResolver recipientResolver,
        IUserEmailResolver emails,
        IScribeRenderClient scribe,
        IRecipientLocale locales,
        ITenantHostResolver hosts,
        IOptions<PortalOptions> portal,
        TimeProvider clock,
        ICorrelationContext correlation,
        ILogger<TenantStatusChangedIntegrationEvent> logger,
        CancellationToken ct
    )
    {
        if (
            evt.IsActive
            || !string.Equals(evt.Status, ClosedStatus, StringComparison.Ordinal)
            || evt.ExportWindowEndsAtUtc is not { } exportEnds
            || evt.ChangedTenantId == Guid.Empty
            || evt.ChangedTenantId == PlatformTenant.Id
        )
            return;

        // Un re-anuncio tardío de un cierre viejo ya no tiene nada que exportar.
        if (exportEnds <= clock.GetUtcNow().UtcDateTime)
            return;

        using (correlation.Push(Correlation.From(evt.CorrelationId, evt.EventId)))
        {
            var officeId = evt.ChangedTenantId;
            var owner = await recipientResolver.ResolveAsync(
                new TenantOwnerAudience(officeId),
                RecipientValidation.None,
                ct
            );
            var admins = await recipientResolver.ResolveAsync(
                new ByPermission(officeId, OfficeComplianceRecipients.SettingsManagePermission),
                RecipientValidation.None,
                ct
            );
            var recipients = (owner.IsSuccess ? owner.Value : [])
                .Concat(admins.IsSuccess ? admins.Value : [])
                .Distinct()
                .ToArray();
            if (recipients.Length == 0)
            {
                logger.LogWarning(
                    "Office closed notice {EventId} for tenant {TenantId} has no administrator to receive it.",
                    evt.EventId,
                    officeId
                );
                return;
            }

            var alert = new OfficeAdminAlert(
                officeId,
                NoticeId(officeId, exportEnds),
                SourceEventType,
                evt.OccurredOn,
                NotificationKinds.TenantOfficeClosed,
                EmailEventKey,
                new Dictionary<string, object?>
                {
                    ["export_until_date"] = ScribeDates.Date(DateOnly.FromDateTime(exportEnds)),
                    ["export_url"] = await ExportUrlAsync(officeId, hosts, portal.Value, ct),
                },
                new Dictionary<string, string>(),
                officeId.ToString(),
                WithInApp: false
            );
            var sender = new OfficeAdminAlertSender(dispatcher, emails, scribe, locales, correlation.CorrelationId);
            await sender.SendAsync(alert, recipients, ct);
        }
    }

    // Solo el subdominio de la oficina; sin host el correo sale sin botón (nunca otra base, D-04).
    private static async Task<string?> ExportUrlAsync(
        Guid officeId,
        ITenantHostResolver hosts,
        PortalOptions portal,
        CancellationToken ct
    )
    {
        try
        {
            var host = await hosts.ResolveRequiredHostAsync(officeId, ct);
            return $"{TenantEmailLinks.RequiredStaffBase(host, portal)}{ExportPath}";
        }
        catch (TenantHostUnavailableException)
        {
            return null;
        }
    }

    // Mismo cierre (oficina y fin de la ventana) = mismo id: el dispatcher deduplica por id y destinatario.
    private static Guid NoticeId(Guid officeId, DateTime exportEnds) =>
        new(
            SHA256
                .HashData(
                    Encoding.UTF8.GetBytes($"{NotificationKinds.TenantOfficeClosed}|{officeId:N}|{exportEnds.Ticks}")
                )
                .AsSpan(0, 16)
        );
}
