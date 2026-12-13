using BuildingBlocks.Authorization;
using TaxVision.Notification.Application.Abstractions;

namespace TaxVision.Notification.Application.Common;

/// <summary>
/// Manda un <see cref="OfficeAdminAlert"/> al dueño y a quien tiene el permiso de la audiencia: correo en el idioma de
/// cada uno y campana. El correo se arma primero (lo único que puede fallar es Scribe), así un reintento no repite la
/// campana (ni el push, si el aviso lo lleva); el <c>SourceEventId</c> deduplica por destinatario y una dirección repetida recibe un solo correo.
/// </summary>
public sealed class OfficeAdminAlertSender(
    NotificationDispatcher dispatcher,
    IUserEmailResolver emails,
    IScribeRenderClient scribe,
    IRecipientLocale locales,
    string correlationId
)
{
    public static Task<IReadOnlyList<Guid>> RecipientsAsync(
        Guid tenantId,
        string permission,
        IRecipientResolver resolver,
        CancellationToken ct
    ) =>
        OfficeAlertRecipients.ResolveOwnerAndSubscribersAsync(
            tenantId,
            permission,
            new RecipientValidation(
                RequiredCapability: permission,
                RequiredModule: PermissionModuleMap.ModuleFor(permission)
            ),
            resolver,
            ct
        );

    public async Task SendAsync(OfficeAdminAlert alert, IReadOnlyList<Guid> recipients, CancellationToken ct)
    {
        var renders = new RecipientRenders(
            scribe,
            alert.EmailEventKey,
            alert.TenantId,
            ScribeRenderAudience.Staff,
            alert.EmailVariables
        );
        var email = new EmailContent(alert.EmailEventKey, alert.EmailVariables, Render: renders.ForAsync);
        foreach (var target in await EmailTargetsAsync(alert.TenantId, recipients, renders, ct))
            await dispatcher.DispatchAsync(Intent(alert, target, email: email), ct);

        if (!alert.WithInApp)
            return;

        var inApp = new InAppContent(Params: alert.InAppParams, ResourceId: alert.ResourceId);
        foreach (var userId in recipients)
            await dispatcher.DispatchAsync(
                Intent(alert, new NotificationTarget(userId), inApp: inApp) with
                {
                    Push = alert.WithPush ? new PushContent() : null,
                },
                ct
            );
    }

    /// <summary>
    /// CP-11: solo correo a una dirección sin usuario (p. ej. el contacto de la oficina cuando no queda nadie). En el
    /// idioma de la oficina; sin campana.
    /// </summary>
    public async Task SendToAddressAsync(OfficeAdminAlert alert, string address, CancellationToken ct)
    {
        var renders = new RecipientRenders(
            scribe,
            alert.EmailEventKey,
            alert.TenantId,
            ScribeRenderAudience.Staff,
            alert.EmailVariables
        );
        var locale = await locales.ForOfficeEmailAsync(alert.TenantId, address, ct);
        await renders.ForAsync(locale, ct);
        var email = new EmailContent(alert.EmailEventKey, alert.EmailVariables, Render: renders.ForAsync);
        await dispatcher.DispatchAsync(
            Intent(alert, new NotificationTarget(null, address, Locale: locale), email: email),
            ct
        );
    }

    // Un render por idioma, todos antes de encolar; sin dirección o con una repetida no hay correo.
    private async Task<List<NotificationTarget>> EmailTargetsAsync(
        Guid tenantId,
        IReadOnlyList<Guid> recipients,
        RecipientRenders renders,
        CancellationToken ct
    )
    {
        var languages = new RecipientLocaleCache(locales, tenantId);
        var targets = new List<NotificationTarget>();
        foreach (var userId in recipients)
        {
            var address = await emails.ResolveAsync(tenantId, userId, ct);
            if (string.IsNullOrWhiteSpace(address) || targets.Exists(t => Same(t.Email, address)))
                continue;
            var locale = await languages.ForUserAsync(userId, ct);
            await renders.ForAsync(locale, ct);
            targets.Add(new NotificationTarget(userId, address, Locale: locale));
        }
        return targets;
    }

    private NotificationIntent Intent(
        OfficeAdminAlert alert,
        NotificationTarget target,
        EmailContent? email = null,
        InAppContent? inApp = null
    ) =>
        new(
            alert.Kind,
            alert.TenantId,
            target,
            alert.SourceEventId,
            alert.SourceEventType,
            alert.OccurredAtUtc,
            correlationId,
            InApp: inApp,
            Email: email
        );

    private static bool Same(string? left, string right) =>
        string.Equals(left, right, StringComparison.OrdinalIgnoreCase);
}
