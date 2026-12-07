using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using MailKit;
using MailKit.Net.Smtp;
using MailKit.Security;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TaxVision.Notification.Application.Email.Accounts;
using TaxVision.Notification.Domain.Emailing.Accounts;
using TaxVision.Notification.Infrastructure.Email.Campaign;
using Fields = TaxVision.Notification.Domain.Emailing.Accounts.PlatformEmailAccountFields;

namespace TaxVision.Notification.Infrastructure.Email.Accounts;

/// <summary>
/// Pruebas sin efectos: por SMTP conecta e inicia sesión; por API lee una fila de actividad. Nunca envía un correo ni
/// registra la respuesta.
/// </summary>
public sealed class PlatformEmailAccountTester(
    IHttpClientFactory clients,
    ICampaignEmailSettings settings,
    IOptionsMonitor<CampaignEmailOptions> configured,
    ILogger<PlatformEmailAccountTester> logger
) : IPlatformEmailAccountTester
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(15);

    /// <summary>Llave válida sin permiso para leer la actividad: sirve para enviar.</summary>
    private const string PermissionDenied = "ENDPOINT_PERMISSION_DENIED";

    public async Task<EmailAccountConnectionCheck> TestAsync(
        string code,
        IReadOnlyDictionary<string, string>? candidate,
        CancellationToken ct
    )
    {
        if (code != PlatformEmailAccountDefinitions.Campaigns)
            return new EmailAccountConnectionCheck(EmailAccountConnectionOutcome.NotTestable);

        var options = candidate is null
            ? await settings.CurrentAsync(ct)
            : PlatformEmailSettings.Merge(configured.CurrentValue, candidate);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(Timeout);
        try
        {
            return PlatformCampaignEmailProvider.UsesApi(options)
                ? await TestApiAsync(options.Api, limit.Token)
                : await TestSmtpAsync(options.Smtp, limit.Token);
        }
        catch (Exception ex)
            when (ex is HttpRequestException or SocketException or IOException or ProtocolException or CommandException
                || ex is SslHandshakeException or NotSupportedException
                || (ex is OperationCanceledException && !ct.IsCancellationRequested)
            )
        {
            logger.LogWarning("Campaign email connection test failed: {Failure}", ex.GetType().Name);
            return new EmailAccountConnectionCheck(EmailAccountConnectionOutcome.Unreachable);
        }
    }

    private static async Task<EmailAccountConnectionCheck> TestSmtpAsync(
        CampaignEmailOptions.SmtpOptions smtp,
        CancellationToken ct
    )
    {
        if (string.IsNullOrWhiteSpace(smtp.Host) || string.IsNullOrWhiteSpace(smtp.Username))
            return new EmailAccountConnectionCheck(EmailAccountConnectionOutcome.NotConfigured);

        using var client = new SmtpClient();
        try
        {
            await CampaignSmtpConnection.ConnectAsync(client, smtp, ct);
            await client.AuthenticateAsync(smtp.Username, smtp.Password ?? string.Empty, ct);
        }
        catch (HostNotAllowedException)
        {
            return Rejected(Fields.Host);
        }
        catch (AuthenticationException)
        {
            return Rejected(Fields.Password);
        }

        await client.DisconnectAsync(true, ct);
        return new EmailAccountConnectionCheck(EmailAccountConnectionOutcome.Succeeded);
    }

    private async Task<EmailAccountConnectionCheck> TestApiAsync(
        CampaignEmailOptions.ApiOptions api,
        CancellationToken ct
    )
    {
        if (string.IsNullOrWhiteSpace(api.ApiKey))
            return new EmailAccountConnectionCheck(EmailAccountConnectionOutcome.NotConfigured);

        using var request = new HttpRequestMessage(HttpMethod.Post, "activity/search")
        {
            Content = JsonContent.Create(new { limit = 1 }),
        };
        request.Headers.Add(Smtp2GoApiCampaignEmailProvider.ApiKeyHeader, api.ApiKey);
        using var response = await clients
            .CreateClient(Smtp2GoApiCampaignEmailProvider.ClientName)
            .SendAsync(request, ct);
        var body = response.IsSuccessStatusCode ? string.Empty : await response.Content.ReadAsStringAsync(ct);
        return Classify(response.StatusCode, body);
    }

    /// <summary>SMTP2GO contesta 400 a una llave que no existe, no 401.</summary>
    internal static EmailAccountConnectionCheck Classify(HttpStatusCode status, string body) =>
        (int)status is >= 200 and < 300
        || status == HttpStatusCode.Forbidden
        || body.Contains(PermissionDenied, StringComparison.Ordinal)
            ? new EmailAccountConnectionCheck(EmailAccountConnectionOutcome.Succeeded)
        : status is HttpStatusCode.BadRequest or HttpStatusCode.Unauthorized ? Rejected(Fields.ApiKey)
        : new EmailAccountConnectionCheck(EmailAccountConnectionOutcome.Unreachable);

    private static EmailAccountConnectionCheck Rejected(string field) =>
        new(EmailAccountConnectionOutcome.Rejected, field);
}
