using System.Globalization;
using BuildingBlocks.Authorization;
using BuildingBlocks.Common;
using BuildingBlocks.Messaging.CampaignsIntegrationEvents;
using Microsoft.Extensions.Options;
using TaxVision.Notification.Application.Abstractions;
using TaxVision.Notification.Application.Common;
using TaxVision.Notification.Domain.Catalog;

namespace TaxVision.Notification.Application.Consumers;

/// <summary>
/// La oficina cruzó el 80 % o el 100 % de su cuota gratuita del mes en Push o In-App (Campaigns solo lo publica con
/// los límites aplicados). Avisa al dueño y a quien administra campañas: campana siempre y, al 100 %, también correo en
/// el idioma de cada uno. El correo se arma primero (lo único que puede fallar es Scribe), así un reintento no repite la
/// campana; el <c>EventId</c> llega fijo por umbral y período y deduplica por destinatario.
/// </summary>
public static class CampaignChannelQuotaThresholdReachedConsumer
{
    public const string EmailEventKey = "campaigns.channel_quota_reached.v1";

    private const string SourceEventType = "campaigns.channel_quota_threshold_reached.v1";
    private const int ReachedPercent = 100;
    private static readonly CultureInfo English = CultureInfo.GetCultureInfo("en-US");

    public static async Task Handle(
        CampaignChannelQuotaThresholdReachedIntegrationEvent evt,
        NotificationDispatcher dispatcher,
        IRecipientResolver recipientResolver,
        IUserEmailResolver emails,
        IScribeRenderClient scribe,
        ITenantHostResolver hosts,
        IOptions<PortalOptions> portal,
        IRecipientLocale locales,
        ICorrelationContext correlation,
        CancellationToken ct
    )
    {
        using (correlation.Push(Correlation.From(evt.CorrelationId, evt.EventId)))
        {
            var recipients = await RecipientsAsync(evt, recipientResolver, ct);
            if (recipients.Count == 0)
                return;

            if (evt.ThresholdPercent >= ReachedPercent)
            {
                var link = TenantEmailLinks.StaffBase(await hosts.ResolveHostAsync(evt.TenantId, ct), portal.Value);
                var mail = new QuotaMail(dispatcher, emails, scribe, locales, correlation.CorrelationId);
                await mail.SendAsync(evt, recipients, Variables(evt, link), ct);
            }

            foreach (var userId in recipients)
                await dispatcher.DispatchAsync(InAppIntent(evt, userId, correlation.CorrelationId), ct);
        }
    }

    private static Task<IReadOnlyList<Guid>> RecipientsAsync(
        CampaignChannelQuotaThresholdReachedIntegrationEvent evt,
        IRecipientResolver resolver,
        CancellationToken ct
    ) =>
        OfficeAlertRecipients.ResolveOwnerAndSubscribersAsync(
            evt.TenantId,
            CampaignsPermissions.Manage,
            new RecipientValidation(
                RequiredCapability: CampaignsPermissions.Manage,
                RequiredModule: PermissionModuleMap.ModuleFor(CampaignsPermissions.Manage)
            ),
            resolver,
            ct
        );

    // Nombre del canal tal como lo lee la oficina, igual en inglés y en español.
    private static string ChannelLabel(CampaignChannelQuotaThresholdReachedIntegrationEvent evt) =>
        evt.Channel == "InApp" ? "in-app" : "push";

    private static Dictionary<string, object?> Variables(
        CampaignChannelQuotaThresholdReachedIntegrationEvent evt,
        string staffBase
    ) =>
        new()
        {
            ["channel_label"] = ChannelLabel(evt),
            ["limit_label"] = evt.Limit.ToString("N0", English),
            ["resets_at"] = evt.PeriodEndUtc is { } resets ? ScribeDates.Instant(resets) : null,
            ["campaigns_url"] = $"{staffBase.TrimEnd('/')}/campaigns",
        };

    private static NotificationIntent InAppIntent(
        CampaignChannelQuotaThresholdReachedIntegrationEvent evt,
        Guid userId,
        string correlationId
    ) =>
        new(
            KindOf(evt),
            evt.TenantId,
            new NotificationTarget(userId),
            evt.EventId,
            SourceEventType,
            evt.OccurredOn,
            correlationId,
            InApp: new InAppContent(
                Params: new Dictionary<string, string>
                {
                    ["channel"] = ChannelLabel(evt),
                    ["percent"] = evt.ThresholdPercent.ToString(CultureInfo.InvariantCulture),
                    ["limit"] = evt.Limit.ToString(CultureInfo.InvariantCulture),
                }
            )
        );

    private static string KindOf(CampaignChannelQuotaThresholdReachedIntegrationEvent evt) =>
        evt.ThresholdPercent >= ReachedPercent
            ? NotificationKinds.CampaignsChannelQuotaReached
            : NotificationKinds.CampaignsChannelQuotaApproaching;

    /// <summary>Un render por idioma y lector, todos antes de encolar; una dirección repetida recibe uno solo.</summary>
    private sealed class QuotaMail(
        NotificationDispatcher dispatcher,
        IUserEmailResolver emails,
        IScribeRenderClient scribe,
        IRecipientLocale locales,
        string correlationId
    )
    {
        public async Task SendAsync(
            CampaignChannelQuotaThresholdReachedIntegrationEvent evt,
            IReadOnlyList<Guid> recipients,
            Dictionary<string, object?> variables,
            CancellationToken ct
        )
        {
            var renders = new RecipientRenders(
                scribe,
                EmailEventKey,
                evt.TenantId,
                ScribeRenderAudience.Staff,
                variables
            );
            var languages = new RecipientLocaleCache(locales, evt.TenantId);
            var targets = new List<NotificationTarget>();
            foreach (var userId in recipients)
            {
                var address = await emails.ResolveAsync(evt.TenantId, userId, ct);
                if (string.IsNullOrWhiteSpace(address) || targets.Exists(t => Same(t.Email, address)))
                    continue;
                var locale = await languages.ForUserAsync(userId, ct);
                await renders.ForAsync(locale, ct);
                targets.Add(new NotificationTarget(userId, address, Locale: locale));
            }

            foreach (var target in targets)
                await dispatcher.DispatchAsync(
                    new NotificationIntent(
                        NotificationKinds.CampaignsChannelQuotaReached,
                        evt.TenantId,
                        target,
                        evt.EventId,
                        SourceEventType,
                        evt.OccurredOn,
                        correlationId,
                        Email: new EmailContent(EmailEventKey, variables, Render: renders.ForAsync)
                    ),
                    ct
                );
        }

        private static bool Same(string? left, string right) =>
            string.Equals(left, right, StringComparison.OrdinalIgnoreCase);
    }
}
