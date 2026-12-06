using System.Net;
using BuildingBlocks.Infrastructure.Resilience;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using TaxVision.Postmaster.Application.Abstractions;
using TaxVision.Postmaster.Domain.Sending;
using TaxVision.Postmaster.Infrastructure.Providers.Smtp;

namespace TaxVision.Postmaster.Tests.Providers;

/// <summary>
/// SSRF al conectar: el relay del sistema se resuelve antes de abrir el socket y se conecta a la IP validada. Un nombre
/// que resuelve a la red propia o a metadatos no se conecta; solo los hosts listados en configuración se exceptúan.
/// </summary>
public sealed class SmtpHostGuardTests
{
    [Fact]
    public async Task A_name_resolving_to_a_private_address_is_blocked()
    {
        var guard = Guard(resolve: "10.0.0.7");

        var target = await guard.ResolveAsync("smtp.attacker.example", CancellationToken.None);

        Assert.False(target.Allowed);
    }

    [Fact]
    public async Task A_public_name_connects_to_its_validated_addresses()
    {
        var guard = Guard(resolve: "93.184.216.34");

        var target = await guard.ResolveAsync("smtp.example.com", CancellationToken.None);

        Assert.True(target.Allowed);
        Assert.Equal([IPAddress.Parse("93.184.216.34")], target.Addresses);
    }

    [Fact]
    public async Task A_host_listed_in_configuration_is_used_by_name()
    {
        var resolved = 0;
        var guard = new SmtpHostGuard(
            Options.Create(new SmtpHostGuardOptions { AllowedInternalHosts = ["localhost"] }),
            (_, _) =>
            {
                resolved++;
                return Task.FromResult(new[] { IPAddress.Loopback });
            }
        );

        var target = await guard.ResolveAsync("LOCALHOST", CancellationToken.None);

        Assert.True(target.Allowed);
        Assert.Empty(target.Addresses);
        Assert.Equal(0, resolved);
    }

    [Fact]
    public async Task The_sender_does_not_connect_to_a_blocked_host()
    {
        var sender = new SmtpEmailSender(
            NullLogger<SmtpEmailSender>.Instance,
            new HttpResiliencePipelineRegistry(),
            Guard(resolve: "169.254.169.254")
        );

        var result = await sender.SendAsync(
            Message(),
            new RenderedContent("Welcome", "<p>Hi</p>", "Hi"),
            new ResolvedEmailProvider(
                "system-smtp",
                "metadata.attacker.example",
                587,
                true,
                null,
                null,
                "no-reply@taxoffix.com",
                "TaxOffix",
                60
            ),
            [],
            [],
            CancellationToken.None
        );

        Assert.False(result.Success);
        Assert.Contains("not allowed", result.ErrorReason, StringComparison.OrdinalIgnoreCase);
    }

    private static SmtpHostGuard Guard(string resolve) =>
        new(Options.Create(new SmtpHostGuardOptions()), (_, _) => Task.FromResult(new[] { IPAddress.Parse(resolve) }));

    private static SentMessage Message()
    {
        var message = SentMessage
            .Queue(
                tenantId: Guid.NewGuid(),
                idempotencyKey: Guid.NewGuid().ToString("N"),
                subject: "Welcome",
                fromAddress: "no-reply@taxoffix.com",
                stream: EmailStream.Transactional,
                providerCode: "system-smtp",
                notificationLogId: null,
                correlationId: null,
                fromDisplayName: "TaxOffix",
                replyTo: null,
                templateKey: null,
                queuedAtUtc: DateTime.UtcNow
            )
            .Value;
        message.AddRecipient("customer@example.com", RecipientType.To, "Customer");
        return message;
    }
}
