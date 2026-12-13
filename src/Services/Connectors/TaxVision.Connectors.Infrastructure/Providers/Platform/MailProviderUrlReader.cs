using Microsoft.Extensions.Options;
using TaxVision.Connectors.Application.Platform.Providers;
using TaxVision.Connectors.Domain.Shared;
using TaxVision.Connectors.Infrastructure.Providers.OAuth;

namespace TaxVision.Connectors.Infrastructure.Providers.Platform;

public sealed class MailProviderUrlReader(
    IOptions<GoogleOAuthOptions> google,
    IOptions<MicrosoftOAuthOptions> microsoft
) : IMailProviderUrlReader
{
    private const string GmailPushPath = "/connectors/webhooks/gmail-push";

    public MailProviderUrls For(ProviderCode provider) =>
        provider switch
        {
            // El webhook va en la suscripción de Pub/Sub. El de Microsoft lo registra este servicio solo.
            ProviderCode.Gmail => new MailProviderUrls(
                Present(google.Value.RedirectUri),
                Present(PushUrl(google.Value.RedirectUri))
            ),
            ProviderCode.Graph => new MailProviderUrls(
                Present(microsoft.Value.RedirectUri, microsoft.Value.AdminConsentRedirectUri),
                []
            ),
            _ => new MailProviderUrls([], []),
        };

    private static string? PushUrl(string redirectUri) =>
        Uri.TryCreate(redirectUri, UriKind.Absolute, out var uri)
            ? uri.GetLeftPart(UriPartial.Authority) + GmailPushPath
            : null;

    private static IReadOnlyList<string> Present(params string?[] urls) =>
        urls.OfType<string>().Where(url => url.Length > 0).Distinct(StringComparer.Ordinal).ToList();
}
