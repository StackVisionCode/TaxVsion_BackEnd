using BuildingBlocks.Infrastructure.Resilience;
using MailKit.Net.Smtp;
using MailKit.Security;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Polly.CircuitBreaker;
using TaxVision.Postmaster.Application.Abstractions;
using TaxVision.Postmaster.Domain.Providers;
using TaxVision.Postmaster.Domain.Sending;
using TaxVision.Postmaster.Infrastructure.Providers;
using TaxVision.Postmaster.Infrastructure.Providers.Smtp;

namespace TaxVision.Postmaster.Tests.Providers;

/// <summary>
/// CA-18 (D-100): el respaldo es el segundo proveedor del sistema habilitado (apagado si no hay), y solo
/// los fallos del proveedor (pasajeros o de la cuenta) habilitan el cambio.
/// </summary>
public sealed class SystemBackupProviderTests
{
    private static SystemEmailProvider Provider(string code, DateTime createdAtUtc) =>
        SystemEmailProvider
            .Create(
                providerCode: code,
                displayName: code,
                providerType: EmailProviderType.Smtp,
                fromAddressDefault: "no-reply@taxoffix.com",
                fromDisplayNameDefault: "TaxOffix",
                host: $"{code}.example.com",
                port: 587,
                useTls: true,
                username: null,
                passwordCipher: null,
                rateLimitPerMinute: 60,
                createdAtUtc: createdAtUtc
            )
            .Value;

    [Fact]
    public async Task With_a_single_provider_there_is_no_backup()
    {
        var repository = new FakeSystemEmailProviderRepository();
        await repository.AddAsync(Provider("system-smtp", DateTime.UtcNow));

        var backup = await new ProviderResolver(repository, new FakeSecretProtector()).ResolveSystemBackupAsync(
            CancellationToken.None
        );

        Assert.Null(backup);
    }

    [Fact]
    public async Task The_second_enabled_provider_is_the_backup()
    {
        var repository = new FakeSystemEmailProviderRepository();
        await repository.AddAsync(Provider("system-smtp", DateTime.UtcNow.AddDays(-1)));
        await repository.AddAsync(Provider("backup", DateTime.UtcNow));

        var backup = await new ProviderResolver(repository, new FakeSecretProtector()).ResolveSystemBackupAsync(
            CancellationToken.None
        );

        Assert.Equal("backup", backup!.ProviderCode);
        Assert.Equal("backup.example.com", backup.Host);
    }

    [Fact]
    public async Task A_disabled_second_provider_turns_the_backup_off()
    {
        var repository = new FakeSystemEmailProviderRepository();
        await repository.AddAsync(Provider("system-smtp", DateTime.UtcNow.AddDays(-1)));
        var second = Provider("backup", DateTime.UtcNow);
        second.Disable(DateTime.UtcNow);
        await repository.AddAsync(second);

        var backup = await new ProviderResolver(repository, new FakeSecretProtector()).ResolveSystemBackupAsync(
            CancellationToken.None
        );

        Assert.Null(backup);
    }

    public static TheoryData<Exception, ProviderFailureKind?> Failures() =>
        new()
        {
            { new BrokenCircuitException(), ProviderFailureKind.Transient },
            { new AuthenticationException("535 Authentication failed"), ProviderFailureKind.Account },
            {
                new SmtpCommandException(
                    SmtpErrorCode.SenderNotAccepted,
                    SmtpStatusCode.MailboxUnavailable,
                    "550 account suspended"
                ),
                ProviderFailureKind.Account
            },
            {
                new SmtpCommandException(
                    SmtpErrorCode.SenderNotAccepted,
                    SmtpStatusCode.ServiceNotAvailable,
                    "421 try later"
                ),
                ProviderFailureKind.Transient
            },
            {
                new SmtpCommandException(
                    SmtpErrorCode.MessageNotAccepted,
                    SmtpStatusCode.InsufficientStorage,
                    "452 try later"
                ),
                ProviderFailureKind.Transient
            },
            {
                new SmtpCommandException(
                    SmtpErrorCode.UnexpectedStatusCode,
                    SmtpStatusCode.ServiceNotAvailable,
                    "421 too many connections"
                ),
                ProviderFailureKind.Transient
            },
            // El contenido del correo: otro proveedor lo rechazaría igual.
            {
                new SmtpCommandException(
                    SmtpErrorCode.MessageNotAccepted,
                    SmtpStatusCode.TransactionFailed,
                    "554 message rejected"
                ),
                null
            },
            // Se cortó a mitad: pudo haber salido, no se arriesga un envío doble.
            { new SmtpProtocolException("connection lost"), null },
        };

    [Theory]
    [MemberData(nameof(Failures))]
    public void Only_provider_failures_allow_the_switch(Exception failure, ProviderFailureKind? expected) =>
        Assert.Equal(expected, SmtpEmailSender.ClassifyFailure(failure));

    [Fact]
    public async Task A_relay_that_refuses_the_connection_is_reported_as_unreachable()
    {
        var sender = new SmtpEmailSender(
            NullLogger<SmtpEmailSender>.Instance,
            new HttpResiliencePipelineRegistry(),
            new SmtpHostGuard(
                Options.Create(new SmtpHostGuardOptions { AllowedInternalHosts = ["localhost"] }),
                (_, _) => Task.FromResult(Array.Empty<System.Net.IPAddress>())
            )
        );
        var message = SentMessage
            .Queue(
                tenantId: Guid.NewGuid(),
                idempotencyKey: Guid.NewGuid().ToString("N"),
                subject: "Your code",
                fromAddress: "no-reply@taxoffix.com",
                stream: EmailStream.Transactional,
                providerCode: "system-smtp",
                notificationLogId: null,
                correlationId: null,
                fromDisplayName: null,
                replyTo: null,
                templateKey: null,
                queuedAtUtc: DateTime.UtcNow
            )
            .Value;
        message.AddRecipient("cliente@example.com", RecipientType.To, null);

        var error = await Assert.ThrowsAsync<EmailProviderUnreachableException>(() =>
            sender.SendAsync(
                message,
                new RenderedContent("Your code", "<p>1</p>", "1"),
                new ResolvedEmailProvider(
                    "system-smtp",
                    "localhost",
                    1,
                    false,
                    null,
                    null,
                    "no-reply@taxoffix.com",
                    "TaxOffix",
                    60
                ),
                [],
                [],
                CancellationToken.None
            )
        );

        Assert.Equal("system-smtp", error.ProviderCode);
    }
}
