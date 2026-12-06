using BuildingBlocks.Authorization;
using BuildingBlocks.Common;
using BuildingBlocks.Messaging.CloudStorageIntegrationEvents;
using TaxVision.Notification.Application.Abstractions;
using TaxVision.Notification.Application.Common;
using TaxVision.Notification.Domain.Catalog;

namespace TaxVision.Notification.Application.Consumers;

/// <summary>
/// V2-F2-L08 (DV2-16): un operador abrió la vista previa de un archivo en moderación. Avisa a la oficina dueña
/// (owner + suscriptores de alertas de almacenamiento). Sin nombre de archivo: solo el id como recurso.
/// Idempotente por <c>EventId</c> en el dispatcher.
/// </summary>
public static class ModerationPreviewAccessedConsumer
{
    public static async Task Handle(
        ModerationPreviewAccessedIntegrationEvent evt,
        NotificationDispatcher dispatcher,
        IRecipientResolver recipientResolver,
        ICorrelationContext correlation,
        CancellationToken ct
    )
    {
        using (correlation.Push(Correlation.From(evt.CorrelationId, evt.EventId)))
        {
            var recipients = await OfficeAlertRecipients.ResolveOwnerAndSubscribersAsync(
                evt.TenantId,
                NotificationPermissions.StorageAlerts,
                new RecipientValidation(
                    RequiredCapability: CloudStoragePermissions.SettingsManage,
                    RequiredModule: PermissionModuleMap.ModuleFor(CloudStoragePermissions.SettingsManage),
                    ExcludeActorUserId: null
                ),
                recipientResolver,
                ct
            );

            const string title = "A platform reviewer opened a file";
            const string body = "A platform reviewer opened a file in your office that is under content review.";
            foreach (var userId in recipients)
            {
                await dispatcher.DispatchAsync(
                    new NotificationIntent(
                        NotificationKinds.CloudStorageModerationPreviewAccessed,
                        evt.TenantId,
                        new NotificationTarget(userId),
                        evt.EventId,
                        "cloudstorage.moderation_preview.accessed.v1",
                        evt.OccurredOn,
                        correlation.CorrelationId,
                        InApp: new InAppContent(
                            ResourceId: evt.FileId.ToString(),
                            FallbackTitle: title,
                            FallbackBody: body
                        )
                    ),
                    ct
                );
            }
        }
    }
}
