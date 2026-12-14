using System.Net;
using System.Net.Sockets;
using BuildingBlocks.Infrastructure.Resilience;
using MailKit.Net.Smtp;
using MailKit.Security;
using Microsoft.Extensions.Logging;
using MimeKit;
using Polly;
using Polly.CircuitBreaker;
using Polly.Retry;
using TaxVision.Postmaster.Application.Abstractions;
using TaxVision.Postmaster.Application.Sending;
using TaxVision.Postmaster.Domain.Sending;
using TaxVision.Postmaster.Infrastructure.Sending;

namespace TaxVision.Postmaster.Infrastructure.Providers.Smtp;

/// <summary>
/// Implementación SMTP de <see cref="IEmailSender"/> vía MailKit. El MIME lo arma
/// <see cref="MimeMessageBuilder"/> (Fase 3.5) con <c>LinkedResources</c> para logos CID. Transitorios
/// (4xx) reintentan con backoff exponencial vía <see cref="TransientRetryPipeline"/>, propio de este
/// sender y con <c>ShouldHandle</c> específico de <see cref="SmtpCommandException"/> (MailKit no lanza
/// <c>HttpRequestException</c>); rechazos de destinatario (5xx) se aíslan por dirección y no abortan el
/// envío al resto — ver <see cref="SendAsync"/>. Todo el intento (connect + send) pasa además por un
/// <see cref="HttpResiliencePipeline"/> compartido por <c>ProviderCode</c> (F24): tras 5 fallos
/// consecutivos deja de intentar contra ese proveedor por 60s. Su etapa de retry (2 intentos,
/// <c>HttpRequestException</c>/<c>TaskCanceledException</c>) existe pero es efectivamente inerte
/// para SMTP — el retry real de este sender sigue siendo <see cref="TransientRetryPipeline"/>.
/// </summary>
public sealed class SmtpEmailSender(
    ILogger<SmtpEmailSender> logger,
    HttpResiliencePipelineRegistry circuitBreakers,
    SmtpHostGuard hostGuard
) : IEmailSender
{
    public const string HostNotAllowedReason =
        "SMTP host is not allowed: it resolves to an internal, private, loopback or metadata address.";

    private static readonly ResiliencePipeline TransientRetryPipeline = new ResiliencePipelineBuilder()
        .AddRetry(
            new RetryStrategyOptions
            {
                ShouldHandle = new PredicateBuilder().Handle<SmtpCommandException>(IsTransientSmtpFailure),
                MaxRetryAttempts = 3,
                BackoffType = DelayBackoffType.Exponential,
                Delay = TimeSpan.FromSeconds(1),
            }
        )
        .Build();

    public async Task<SendResult> SendAsync(
        SentMessage message,
        RenderedContent content,
        ResolvedEmailProvider provider,
        IReadOnlyList<InlineAssetBytes> inlineAssets,
        IReadOnlyList<OutboundAttachmentBytes> attachments,
        CancellationToken ct
    )
    {
        // SSRF: se valida a dónde apunta el relay antes de armar nada.
        var target = await hostGuard.ResolveAsync(provider.Host, ct);
        if (!target.Allowed)
        {
            logger.LogWarning(
                "SMTP host of provider {ProviderCode} is not allowed; SentMessage {SentMessageId} was not sent.",
                provider.ProviderCode,
                message.Id
            );
            return new SendResult(false, null, HostNotAllowedReason, []);
        }

        var mimeMessage = MimeMessageBuilder.Build(message, content, provider, inlineAssets, attachments);
        var breaker = circuitBreakers.GetOrCreate(provider.ProviderCode);

        try
        {
            return await breaker.ExecuteAsync(
                async token =>
                {
                    using var client = new global::MailKit.Net.Smtp.SmtpClient();
                    try
                    {
                        await ConnectAndAuthenticateAsync(client, provider, target, token);
                    }
                    catch (Exception ex) when (ex is SocketException or IOException)
                    {
                        // CA-18: no se pudo conectar; nada salió.
                        throw new EmailProviderUnreachableException(provider.ProviderCode, ex);
                    }

                    List<RecipientSendOutcome> accepted;
                    List<RecipientSendOutcome> rejected;
                    string response;
                    try
                    {
                        (accepted, rejected, response) = await SendWithPerRecipientRejectionHandlingAsync(
                            client,
                            mimeMessage,
                            message,
                            token
                        );
                    }
                    catch (SmtpCommandException ex) when (IsAccountLimit(ex))
                    {
                        // Se resuelve aquí para que el circuito no se abra y tape el motivo real.
                        logger.LogError(
                            ex,
                            "Provider {ProviderCode} has no sending allowance left; SentMessage {SentMessageId} was not sent.",
                            provider.ProviderCode,
                            message.Id
                        );
                        return new SendResult(
                            false,
                            null,
                            $"The email provider account has no sending allowance left: {ex.Message}",
                            [],
                            ProviderFailure: ProviderFailureKind.Account
                        );
                    }
                    await client.DisconnectAsync(true, token);

                    if (accepted.Count == 0)
                        return new SendResult(
                            false,
                            null,
                            $"All recipients were rejected by the SMTP server: {rejected.FirstOrDefault()?.ErrorReason}",
                            rejected
                        );

                    var outcomes = accepted.Concat(rejected).ToList();
                    return new SendResult(
                        true,
                        mimeMessage.MessageId,
                        null,
                        outcomes,
                        ProviderAcceptance: response,
                        ProviderReference: SmtpRelayAcceptance.ExtractReference(response),
                        InternetMessageId: mimeMessage.MessageId
                    );
                },
                ct
            );
        }
        catch (BrokenCircuitException)
        {
            logger.LogWarning(
                "Circuit breaker open for provider {ProviderCode} — send skipped for SentMessage {SentMessageId}.",
                provider.ProviderCode,
                message.Id
            );
            return new SendResult(
                false,
                null,
                $"Provider '{provider.ProviderCode}' circuit breaker is open.",
                [],
                ProviderFailure: ProviderFailureKind.Transient
            );
        }
        catch (Exception ex) when (ex is SmtpCommandException or SmtpProtocolException or AuthenticationException)
        {
            logger.LogWarning(
                ex,
                "SMTP send failed for SentMessage {SentMessageId} via {Host}.",
                message.Id,
                provider.Host
            );
            return new SendResult(false, null, ex.Message, [], ProviderFailure: ClassifyFailure(ex));
        }
    }

    /// <summary>
    /// CA-18 (D-100): fallos del proveedor en los que nada salió, y que otro proveedor podría resolver. Un
    /// rechazo del contenido (5xx tras DATA) o un corte a mitad no cuentan: otro lo rechazaría o se duplicaría.
    /// </summary>
    public static ProviderFailureKind? ClassifyFailure(Exception failure) =>
        failure switch
        {
            BrokenCircuitException => ProviderFailureKind.Transient,
            AuthenticationException => ProviderFailureKind.Account,
            SmtpCommandException limit when IsAccountLimit(limit) => ProviderFailureKind.Account,
            SmtpCommandException { ErrorCode: SmtpErrorCode.RecipientNotAccepted } => null,
            SmtpCommandException command when (int)command.StatusCode is >= 400 and < 500 =>
                ProviderFailureKind.Transient,
            SmtpCommandException { ErrorCode: SmtpErrorCode.SenderNotAccepted or SmtpErrorCode.UnexpectedStatusCode } =>
                ProviderFailureKind.Account,
            _ => null,
        };

    // Cupo de la cuenta agotado. El relay lo contesta en cualquier paso, incluso como si fuera el destinatario.
    private static readonly string[] AccountLimitPhrases =
    [
        "email allowance",
        "sending allowance",
        "sending limit",
        "sending quota",
    ];

    private static bool IsAccountLimit(SmtpCommandException failure) =>
        AccountLimitPhrases.Any(phrase => failure.Message.Contains(phrase, StringComparison.OrdinalIgnoreCase));

    private static async Task ConnectAndAuthenticateAsync(
        global::MailKit.Net.Smtp.SmtpClient client,
        ResolvedEmailProvider provider,
        SmtpConnectTarget target,
        CancellationToken ct
    )
    {
        var socketOptions = provider.UseTls ? SecureSocketOptions.StartTls : SecureSocketOptions.Auto;
        await TransientRetryPipeline.ExecuteAsync(
            async token =>
            {
                // Host de la lista de configuración: por nombre. El resto, a la IP validada (el nombre queda para TLS).
                if (target.Addresses.Count == 0)
                {
                    await client.ConnectAsync(provider.Host, provider.Port, socketOptions, token);
                    return;
                }

                var socket = await OpenSocketAsync(target.Addresses, provider.Port, client.Timeout, token);
                try
                {
                    await client.ConnectAsync(socket, provider.Host, provider.Port, socketOptions, token);
                }
                catch
                {
                    socket.Dispose();
                    throw;
                }
            },
            ct
        );

        if (!string.IsNullOrWhiteSpace(provider.Username) && provider.Password is not null)
            await client.AuthenticateAsync(provider.Username, provider.Password, ct);
    }

    private static async Task<Socket> OpenSocketAsync(
        IReadOnlyList<IPAddress> addresses,
        int port,
        int timeoutMs,
        CancellationToken ct
    )
    {
        SocketException? last = null;
        foreach (var address in addresses)
        {
            var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            if (timeoutMs > 0)
                timeout.CancelAfter(timeoutMs);
            try
            {
                await socket.ConnectAsync(address, port, timeout.Token);
                return socket;
            }
            catch (SocketException ex)
            {
                socket.Dispose();
                last = ex;
            }
            catch
            {
                socket.Dispose();
                throw;
            }
        }

        throw last ?? new SocketException((int)SocketError.HostNotFound);
    }

    /// <summary>
    /// Envía el envelope completo; si el servidor rechaza destinatarios individuales (5xx), los
    /// aísla en <c>rejected</c> y reintenta una sola vez con el resto (nunca recursivo/ilimitado).
    /// <c>response</c> es lo que contestó el relay al aceptar.
    /// </summary>
    private async Task<(
        List<RecipientSendOutcome> accepted,
        List<RecipientSendOutcome> rejected,
        string response
    )> SendWithPerRecipientRejectionHandlingAsync(
        global::MailKit.Net.Smtp.SmtpClient client,
        MimeMessage mimeMessage,
        SentMessage message,
        CancellationToken ct
    )
    {
        try
        {
            var response = await TransientRetryPipeline.ExecuteAsync(
                async token => await client.SendAsync(mimeMessage, token),
                ct
            );
            return (BuildAcceptedOutcomes(message, excludedAddresses: []), [], response);
        }
        catch (SmtpCommandException ex) when (ex.ErrorCode == SmtpErrorCode.RecipientNotAccepted && !IsAccountLimit(ex))
        {
            var rejectedAddress = ex.Mailbox?.Address;
            logger.LogWarning(ex, "Recipient {Address} rejected by SMTP server, retrying without it.", rejectedAddress);

            RemoveRecipient(mimeMessage, rejectedAddress);
            // Era el único: no queda a quién enviar.
            if (!mimeMessage.GetRecipients().Any())
                return ([], BuildAllRejectedOutcomes(message, ex.Message), string.Empty);

            var response = await TransientRetryPipeline.ExecuteAsync(
                async token => await client.SendAsync(mimeMessage, token),
                ct
            );

            var excluded = rejectedAddress is null ? [] : new HashSet<string> { rejectedAddress };
            var rejected = BuildRejectedOutcomes(message, excluded, ex.Message);
            return (BuildAcceptedOutcomes(message, excluded), rejected, response);
        }
    }

    private static void RemoveRecipient(MimeMessage mimeMessage, string? address)
    {
        if (address is null)
            return;

        RemoveMatchingMailbox(mimeMessage.To, address);
        RemoveMatchingMailbox(mimeMessage.Cc, address);
        RemoveMatchingMailbox(mimeMessage.Bcc, address);
    }

    private static void RemoveMatchingMailbox(InternetAddressList list, string address)
    {
        var match = list.Mailboxes.FirstOrDefault(m => m.Address == address);
        if (match is not null)
            list.Remove(match);
    }

    private static List<RecipientSendOutcome> BuildAcceptedOutcomes(
        SentMessage message,
        ICollection<string> excludedAddresses
    ) =>
        message
            .Recipients.Where(r => !excludedAddresses.Contains(r.Address))
            .Select(r => new RecipientSendOutcome(r.Id, r.Address, RecipientSendStatus.Sent, null))
            .ToList();

    private static List<RecipientSendOutcome> BuildRejectedOutcomes(
        SentMessage message,
        ICollection<string> rejectedAddresses,
        string reason
    ) =>
        message
            .Recipients.Where(r => rejectedAddresses.Contains(r.Address))
            .Select(r => new RecipientSendOutcome(r.Id, r.Address, RecipientSendStatus.Rejected, reason))
            .ToList();

    private static List<RecipientSendOutcome> BuildAllRejectedOutcomes(SentMessage message, string reason) =>
        message
            .Recipients.Select(r => new RecipientSendOutcome(r.Id, r.Address, RecipientSendStatus.Rejected, reason))
            .ToList();

    private static bool IsTransientSmtpFailure(SmtpCommandException ex) =>
        !IsAccountLimit(ex)
        && ex.ErrorCode is not SmtpErrorCode.RecipientNotAccepted and not SmtpErrorCode.SenderNotAccepted
        && (int)ex.StatusCode is >= 400 and < 500;
}
