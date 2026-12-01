using BuildingBlocks.Results;
using TaxVision.Notification.Application.Abstractions;
using TaxVision.Notification.Domain.Preferences;

namespace TaxVision.Notification.Application.Email.Branding;

/// <summary>
/// SCR-PB: envía una plantilla de ejemplo con la marca GUARDADA (la pinta Scribe con la oficina del token) al correo
/// de quien lo pide. Sale por el sistema en nombre de la oficina (<c>SystemBranded</c>); sin enlaces con token.
/// </summary>
public static class SendBrandingTestEmailHandler
{
    public const string EventKey = "email.branding_test.v1";
    private const string SystemBranded = "SystemBranded";

    public static async Task<Result<BrandingTestEmailResult>> Handle(
        SendBrandingTestEmailCommand command,
        IScribeRenderClient scribe,
        IEmailDispatchGateway gateway,
        CancellationToken ct
    )
    {
        if (string.IsNullOrWhiteSpace(command.Email))
            return Result.Failure<BrandingTestEmailResult>(
                new Error(
                    "EmailBranding.TestRecipientUnavailable",
                    "Your account has no email address to send the test to."
                )
            );

        var render = await scribe.RenderAsync(
            EventKey,
            command.TenantId,
            new Dictionary<string, object?> { ["language"] = LanguageOf(command.Language) },
            ScribeRenderAudience.Client,
            ct
        );
        if (render.IsFailure)
            return Result.Failure<BrandingTestEmailResult>(render.Error);

        var queued = await gateway.QueueEmailAsync(
            render.Value.ToDispatchRequest(
                command.TenantId,
                command.Email,
                EventKey,
                relatedEventId: Guid.NewGuid(),
                command.CorrelationId
            ) with
            {
                SenderPolicy = render.Value.SenderPolicy ?? SystemBranded,
                // Lo pidió el propio usuario: categoría de cuenta (no se apaga por preferencias).
                RecipientUserId = command.UserId,
                Category = NotificationCategory.AccountSecurity,
            },
            ct
        );
        return queued.IsSuccess
            ? Result.Success(new BrandingTestEmailResult(command.Email))
            : Result.Failure<BrandingTestEmailResult>(
                new Error("EmailBranding.TestNotSent", queued.Error ?? "The test email could not be queued.")
            );
    }

    private static string LanguageOf(string? language) =>
        language is not null && language.StartsWith("es", StringComparison.OrdinalIgnoreCase) ? "Es" : "En";
}
