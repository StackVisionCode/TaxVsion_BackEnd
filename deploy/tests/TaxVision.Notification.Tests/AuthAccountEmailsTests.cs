using System.Security.Cryptography;
using BuildingBlocks.Common;
using BuildingBlocks.Infrastructure.Security;
using BuildingBlocks.Messaging.AuthIntegrationEvents;
using BuildingBlocks.Messaging.ClientFormsIntegrationEvents;
using BuildingBlocks.Messaging.EmailIntegrationEvents;
using BuildingBlocks.Results;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using TaxVision.Notification.Application.Abstractions;
using TaxVision.Notification.Application.Common;
using TaxVision.Notification.Application.Consumers;
using TaxVision.Notification.Domain.Notifications;
using TaxVision.Notification.Tests.Lifecycle;
using TaxVision.Notification.Tests.TestDoubles;

namespace TaxVision.Notification.Tests;

/// <summary>
/// Una persona puede tener cuenta de staff y de portal en la misma oficina con el mismo email: cada correo de
/// cuenta dice de cuál habla y enlaza a su superficie.
/// </summary>
public sealed class AuthAccountEmailsTests
{
    private static readonly IOptions<PortalOptions> Portal = Options.Create(
        new PortalOptions { BaseUrl = "https://app.test", ClientBaseUrl = "https://app.test" }
    );

    private const string Host = "acme.taxproffice.com";

    [Fact]
    public async Task A_portal_reset_links_to_the_portal_and_names_the_client_account_and_office()
    {
        var scribe = new CapturingScribe();

        await PasswordResetRequestedConsumer.Handle(
            new PasswordResetRequestedIntegrationEvent
            {
                TenantId = Guid.NewGuid(),
                UserId = Guid.NewGuid(),
                Email = "ana@example.com",
                RawToken = "tok",
                ExpiresAtUtc = DateTime.UtcNow.AddMinutes(30),
                ActorType = "CustomerPortal",
                TenantName = "Acme Tax",
            },
            new CapturingGateway(),
            scribe,
            Portal,
            TestPlatform.Settings,
            new FakeTenantHostResolver(Host),
            Tokens(),
            FixedRecipientLocale.English,
            new Correlation(),
            CancellationToken.None
        );

        var variables = scribe.Rendered.Single().Variables;
        Assert.Equal($"https://{Host}/portal/client/auth/reset-password/new?token=tok", variables["reset_link"]);
        Assert.Equal("portal", variables["account_kind"]);
        Assert.Equal("Acme Tax", variables["office"]);
        // Fase 5: la expiración viaja tipada; Scribe la imprime en la zona de quien lee.
        Assert.Contains(
            "$instant",
            Assert.IsAssignableFrom<IDictionary<string, object?>>(variables["expires_at"]).Keys
        );
        // La cuenta de portal es del cliente: el correo lleva el logo del portal.
        Assert.Equal(ScribeRenderAudience.Client, scribe.Rendered.Single().Audience);
    }

    [Fact]
    public async Task A_workspace_reset_keeps_linking_to_the_office_workspace()
    {
        var scribe = new CapturingScribe();

        await PasswordResetRequestedConsumer.Handle(
            new PasswordResetRequestedIntegrationEvent
            {
                TenantId = Guid.NewGuid(),
                UserId = Guid.NewGuid(),
                Email = "ana@example.com",
                RawToken = "tok",
                ExpiresAtUtc = DateTime.UtcNow.AddMinutes(30),
                ActorType = "TenantEmployee",
                TenantName = "Acme Tax",
            },
            new CapturingGateway(),
            scribe,
            Portal,
            TestPlatform.Settings,
            new FakeTenantHostResolver(Host),
            Tokens(),
            FixedRecipientLocale.English,
            new Correlation(),
            CancellationToken.None
        );

        var variables = scribe.Rendered.Single().Variables;
        Assert.Equal($"https://{Host}/reset-password?token=tok", variables["reset_link"]);
        Assert.Equal("workspace", variables["account_kind"]);
        Assert.Equal(ScribeRenderAudience.Staff, scribe.Rendered.Single().Audience);
    }

    // D-04: sin subdominio de la oficina el reset no sale ni cae al base fijo; Wolverine reintenta.
    [Theory]
    [InlineData(TenantHostUnavailableReason.NoActiveSubdomain, "TenantEmployee")]
    [InlineData(TenantHostUnavailableReason.Transient, "CustomerPortal")]
    public async Task A_reset_without_the_office_subdomain_is_not_sent_and_never_uses_the_fixed_base(
        TenantHostUnavailableReason failure,
        string actorType
    )
    {
        var gateway = new CapturingGateway();
        var scribe = new CapturingScribe();

        var thrown = await Assert.ThrowsAsync<TenantHostUnavailableException>(() =>
            PasswordResetRequestedConsumer.Handle(
                new PasswordResetRequestedIntegrationEvent
                {
                    TenantId = Guid.NewGuid(),
                    UserId = Guid.NewGuid(),
                    Email = "ana@example.com",
                    RawToken = "tok",
                    ExpiresAtUtc = DateTime.UtcNow.AddMinutes(30),
                    ActorType = actorType,
                },
                gateway,
                scribe,
                Portal,
                TestPlatform.Settings,
                new FakeTenantHostResolver(failure: failure),
                Tokens(),
                FixedRecipientLocale.English,
                new Correlation(),
                CancellationToken.None
            )
        );

        Assert.Equal(failure, thrown.Reason);
        Assert.Empty(gateway.Requests);
        Assert.Empty(scribe.Rendered);
    }

    // SP-28: el código del alta llega cifrado y atado a su reto.
    [Fact]
    public async Task The_onboarding_code_is_read_from_the_sealed_payload()
    {
        var scribe = new CapturingScribe();
        var gateway = new CapturingGateway();
        var challengeId = Guid.NewGuid();
        var codec = Codec();

        await OnboardingOtpRequestedConsumer.Handle(
            new OnboardingOtpRequestedIntegrationEvent
            {
                TenantId = BuildingBlocks.Tenancy.PlatformTenant.Id,
                ChallengeId = challengeId,
                Email = "buyer@example.com",
                ProtectedOtpCode = codec.Protect(
                    AuthTokenPayloadSchemas.OnboardingOtp,
                    AuthTokenPayloadSchemas.OnboardingOtpBinding(BuildingBlocks.Tenancy.PlatformTenant.Id, challengeId),
                    new AuthAccountTokenPayload("482913")
                ),
                ExpiresAtUtc = DateTime.UtcNow.AddMinutes(10),
            },
            gateway,
            scribe,
            Portal,
            FixedRecipientLocale.English,
            Tokens(codec),
            new Correlation(),
            CancellationToken.None
        );

        Assert.Equal("482913", scribe.Rendered.Single().Variables["otp_code"]);
        Assert.Single(gateway.Requests);
    }

    [Fact]
    public async Task An_onboarding_code_sealed_for_another_challenge_sends_nothing()
    {
        var scribe = new CapturingScribe();
        var gateway = new CapturingGateway();
        var codec = Codec();

        await OnboardingOtpRequestedConsumer.Handle(
            new OnboardingOtpRequestedIntegrationEvent
            {
                TenantId = BuildingBlocks.Tenancy.PlatformTenant.Id,
                ChallengeId = Guid.NewGuid(),
                Email = "buyer@example.com",
                ProtectedOtpCode = codec.Protect(
                    AuthTokenPayloadSchemas.OnboardingOtp,
                    AuthTokenPayloadSchemas.OnboardingOtpBinding(
                        BuildingBlocks.Tenancy.PlatformTenant.Id,
                        Guid.NewGuid()
                    ),
                    new AuthAccountTokenPayload("482913")
                ),
                ExpiresAtUtc = DateTime.UtcNow.AddMinutes(10),
            },
            gateway,
            scribe,
            Portal,
            FixedRecipientLocale.English,
            Tokens(codec),
            new Correlation(),
            CancellationToken.None
        );

        Assert.Empty(gateway.Requests);
        Assert.Empty(scribe.Rendered);
    }

    // El host sale del subdominio primario activo, no del slug que viajó en el evento.
    [Fact]
    public async Task An_invitation_links_to_the_office_primary_subdomain_not_the_event_subdomain()
    {
        var scribe = new CapturingScribe();

        await InvitationCreatedConsumer.Handle(
            new InvitationCreatedIntegrationEvent
            {
                TenantId = Guid.NewGuid(),
                InvitationId = Guid.NewGuid(),
                Email = "ana@example.com",
                ActorType = "TenantEmployee",
                RawToken = "tok",
                ExpiresAtUtc = DateTime.UtcNow.AddDays(7),
                TenantSubdomain = "old-slug",
            },
            new CapturingGateway(),
            scribe,
            Portal,
            TestPlatform.Settings,
            new FakeTenantHostResolver(Host),
            Tokens(),
            FixedRecipientLocale.English,
            new Correlation(),
            CancellationToken.None
        );

        Assert.Equal($"https://{Host}/accept-invitation?token=tok", scribe.Rendered.Single().Variables["invite_link"]);
    }

    // El link que un Owner manda a un operador abre la consola; la oficina de plataforma no tiene host propio.
    [Fact]
    public async Task Operator_reset_link_points_to_the_console()
    {
        var scribe = new CapturingScribe();

        await PasswordResetRequestedConsumer.Handle(
            new PasswordResetRequestedIntegrationEvent
            {
                TenantId = BuildingBlocks.Tenancy.PlatformTenant.Id,
                UserId = Guid.NewGuid(),
                Email = "carlos@example.com",
                RawToken = "tok",
                ExpiresAtUtc = DateTime.UtcNow.AddHours(24),
                ActorType = "PlatformAdmin",
                Origin = "Administrative",
                RequestedByRole = "platform_owner",
            },
            new CapturingGateway(),
            scribe,
            Options.Create(new PortalOptions { PlatformConsoleBaseUrl = "https://console.test/" }),
            TestPlatform.Settings,
            new FakeTenantHostResolver(),
            Tokens(),
            FixedRecipientLocale.English,
            new Correlation(),
            CancellationToken.None
        );

        var rendered = scribe.Rendered.Single();
        Assert.Equal("https://console.test/reset-password?token=tok", rendered.Variables["reset_link"]);
        // Plantilla propia: la de la oficina diría "An office administrator at…".
        Assert.Equal("auth.password_reset_by_platform_owner.v1", rendered.EventKey);
    }

    // El operador confirma su email nuevo en la consola; la oficina de plataforma no tiene host propio.
    [Fact]
    public async Task Operator_email_change_link_points_to_the_console()
    {
        var scribe = new CapturingScribe();

        await EmailChangeRequestedConsumer.Handle(
            new EmailChangeRequestedIntegrationEvent
            {
                TenantId = BuildingBlocks.Tenancy.PlatformTenant.Id,
                UserId = Guid.NewGuid(),
                CurrentEmail = "carlos@example.com",
                NewEmail = "carlos@taxoffix.test",
                RawToken = "tok",
                ExpiresAtUtc = DateTime.UtcNow.AddHours(24),
                ActorType = "PlatformAdmin",
                TenantName = "Platform",
            },
            new CapturingGateway(),
            scribe,
            Options.Create(new PortalOptions { PlatformConsoleBaseUrl = "https://console.test/" }),
            TestPlatform.Settings,
            new FakeTenantHostResolver(),
            Tokens(),
            FixedRecipientLocale.English,
            new Correlation(),
            CancellationToken.None
        );

        Assert.Equal(
            "https://console.test/confirm-email?token=tok",
            scribe.Rendered.Single(render => render.EventKey != "auth.email_change_security_alert.v1").Variables[
                "confirm_link"
            ]
        );
        Assert.All(
            scribe.Rendered,
            render => Assert.DoesNotContain("Platform", string.Join(" ", render.Variables.Values))
        );
    }

    // V2-F1-L10: el operador acepta en la consola de plataforma, no en el host de una oficina.
    [Fact]
    public async Task Operator_invitation_link_points_to_the_console()
    {
        var scribe = new CapturingScribe();
        var portal = Options.Create(
            new PortalOptions
            {
                BaseUrl = "https://app.test",
                ClientBaseUrl = "https://app.test",
                PlatformConsoleBaseUrl = "https://console.test/",
            }
        );

        await InvitationCreatedConsumer.Handle(
            OperatorInvitation(),
            new CapturingGateway(),
            scribe,
            portal,
            TestPlatform.Settings,
            new FakeTenantHostResolver(),
            Tokens(),
            FixedRecipientLocale.English,
            new Correlation(),
            CancellationToken.None
        );

        Assert.Equal(
            "https://console.test/accept-invitation?token=tok",
            scribe.Rendered.Single().Variables["invite_link"]
        );
    }

    // Sin URL fija, la consola sale del dominio de la plataforma (admin.{dominio}); la oficina de plataforma no tiene host.
    [Fact]
    public async Task Operator_invitation_without_a_fixed_url_links_the_console_of_the_platform_domain()
    {
        var scribe = new CapturingScribe();

        await InvitationCreatedConsumer.Handle(
            OperatorInvitation(),
            new CapturingGateway(),
            scribe,
            Portal,
            TestPlatform.Settings,
            new FakeTenantHostResolver(),
            Tokens(),
            FixedRecipientLocale.English,
            new Correlation(),
            CancellationToken.None
        );

        Assert.Equal(
            "https://admin.taxoffix.io/accept-invitation?token=tok",
            scribe.Rendered.Single().Variables["invite_link"]
        );
    }

    private static InvitationCreatedIntegrationEvent OperatorInvitation() =>
        new()
        {
            TenantId = BuildingBlocks.Tenancy.PlatformTenant.Id,
            InvitationId = Guid.NewGuid(),
            Email = "carlos@example.com",
            ActorType = "PlatformAdmin",
            RawToken = "tok",
            ExpiresAtUtc = DateTime.UtcNow.AddDays(7),
        };

    [Fact]
    public async Task An_invitation_without_the_office_subdomain_is_not_sent()
    {
        var gateway = new CapturingGateway();

        await Assert.ThrowsAsync<TenantHostUnavailableException>(() =>
            InvitationCreatedConsumer.Handle(
                new InvitationCreatedIntegrationEvent
                {
                    TenantId = Guid.NewGuid(),
                    InvitationId = Guid.NewGuid(),
                    Email = "ana@example.com",
                    ActorType = "TenantEmployee",
                    RawToken = "tok",
                    ExpiresAtUtc = DateTime.UtcNow.AddDays(7),
                    TenantSubdomain = "acme",
                },
                gateway,
                new CapturingScribe(),
                Portal,
                TestPlatform.Settings,
                new FakeTenantHostResolver(),
                Tokens(),
                FixedRecipientLocale.English,
                new Correlation(),
                CancellationToken.None
            )
        );

        Assert.Empty(gateway.Requests);
    }

    [Fact]
    public async Task An_email_change_without_the_office_subdomain_is_not_sent()
    {
        var gateway = new CapturingGateway();

        await Assert.ThrowsAsync<TenantHostUnavailableException>(() =>
            EmailChangeRequestedConsumer.Handle(
                new EmailChangeRequestedIntegrationEvent
                {
                    TenantId = Guid.NewGuid(),
                    UserId = Guid.NewGuid(),
                    CurrentEmail = "ana@example.com",
                    NewEmail = "ana.new@example.com",
                    RawToken = "tok",
                    ExpiresAtUtc = DateTime.UtcNow.AddHours(1),
                    ActorType = "CustomerPortal",
                },
                gateway,
                new CapturingScribe(),
                Portal,
                TestPlatform.Settings,
                new FakeTenantHostResolver(),
                Tokens(),
                FixedRecipientLocale.English,
                new Correlation(),
                CancellationToken.None
            )
        );

        Assert.Empty(gateway.Requests);
    }

    [Fact]
    public async Task A_welcome_email_without_the_office_subdomain_is_not_sent()
    {
        var gateway = new CapturingGateway();

        await Assert.ThrowsAsync<TenantHostUnavailableException>(() =>
            UserRegisteredConsumer.Handle(
                new UserRegisteredIntegrationEvent
                {
                    TenantId = Guid.NewGuid(),
                    UserId = Guid.NewGuid(),
                    Email = "ana@example.com",
                    ActorType = "CustomerPortal",
                    Name = "Ana",
                    LastName = "Perez",
                },
                gateway,
                new CapturingScribe(),
                Portal,
                new FakeTenantHostResolver(),
                FixedRecipientLocale.English,
                new Correlation(),
                CancellationToken.None
            )
        );

        Assert.Empty(gateway.Requests);
    }

    /// <summary>Los dos correos del cambio de correo, en el idioma del usuario (la frase del aviso también).</summary>
    [Fact]
    public async Task Email_is_rendered_with_the_recipient_language()
    {
        var scribe = new CapturingScribe();

        await EmailChangeRequestedConsumer.Handle(
            new EmailChangeRequestedIntegrationEvent
            {
                TenantId = Guid.NewGuid(),
                UserId = Guid.NewGuid(),
                CurrentEmail = "ana@example.com",
                NewEmail = "ana.new@example.com",
                RawToken = "tok",
                ExpiresAtUtc = DateTime.UtcNow.AddHours(1),
                ActorType = "CustomerPortal",
                TenantName = "Acme Tax",
            },
            new CapturingGateway(),
            scribe,
            Portal,
            TestPlatform.Settings,
            new FakeTenantHostResolver(Host),
            Tokens(),
            new FixedRecipientLocale("es"),
            new Correlation(),
            CancellationToken.None
        );

        Assert.Equal(2, scribe.Rendered.Count);
        Assert.All(scribe.Rendered, render => Assert.Equal("Es", render.Variables["language"]));
        Assert.Equal(
            "Alguien pidió cambiar el correo de tu cuenta del portal de clientes de Acme Tax a ana.new@example.com.",
            scribe.Rendered.Single(render => render.EventKey == "auth.email_change_security_alert.v1").Variables[
                "description"
            ]
        );
    }

    [Fact]
    public async Task A_client_confirms_a_new_email_in_the_portal_and_the_old_address_is_told_which_account()
    {
        var scribe = new CapturingScribe();
        var gateway = new CapturingGateway();

        await EmailChangeRequestedConsumer.Handle(
            new EmailChangeRequestedIntegrationEvent
            {
                TenantId = Guid.NewGuid(),
                UserId = Guid.NewGuid(),
                CurrentEmail = "ana@example.com",
                NewEmail = "ana.new@example.com",
                RawToken = "tok",
                ExpiresAtUtc = DateTime.UtcNow.AddHours(1),
                ActorType = "CustomerPortal",
                TenantName = "Acme Tax",
            },
            gateway,
            scribe,
            Portal,
            TestPlatform.Settings,
            new FakeTenantHostResolver(Host),
            Tokens(),
            FixedRecipientLocale.English,
            new Correlation(),
            CancellationToken.None
        );

        var confirm = scribe.Rendered.First(render => render.EventKey == "auth.email_change_requested.v1").Variables;
        Assert.Equal($"https://{Host}/portal/client/auth/confirm-email?token=tok", confirm["confirm_link"]);
        Assert.Equal("portal", confirm["account_kind"]);
        Assert.Contains("$instant", Assert.IsAssignableFrom<IDictionary<string, object?>>(confirm["expires_at"]).Keys);
        var warning = scribe
            .Rendered.First(render => render.EventKey == "auth.email_change_security_alert.v1")
            .Variables;
        Assert.Contains("client portal account at Acme Tax", (string)warning["description"]!);
        Assert.Contains(gateway.Requests, request => request.To == "ana@example.com");
        Assert.All(scribe.Rendered, render => Assert.Equal(ScribeRenderAudience.Client, render.Audience));
    }

    [Fact]
    public async Task A_portal_invitation_is_worded_for_the_client_and_never_uses_a_spanish_default()
    {
        var scribe = new CapturingScribe();

        await InvitationCreatedConsumer.Handle(
            new InvitationCreatedIntegrationEvent
            {
                TenantId = Guid.NewGuid(),
                InvitationId = Guid.NewGuid(),
                Email = "ana@example.com",
                ActorType = "CustomerPortal",
                RawToken = "tok",
                ExpiresAtUtc = DateTime.UtcNow.AddDays(7),
                TenantName = "Acme Tax",
                TenantSubdomain = "acme",
            },
            new CapturingGateway(),
            scribe,
            Portal,
            TestPlatform.Settings,
            new FakeTenantHostResolver(Host),
            Tokens(),
            FixedRecipientLocale.English,
            new Correlation(),
            CancellationToken.None
        );

        var variables = scribe.Rendered.Single().Variables;
        Assert.Equal("portal", variables["account_kind"]);
        Assert.Equal("Acme Tax", variables["inviter"]);
        Assert.Contains(
            "$instant",
            Assert.IsAssignableFrom<IDictionary<string, object?>>(variables["expires_at"]).Keys
        );
    }

    // Origin elige la plantilla: el link enviado por la oficina tiene la suya; sin Origin o self-service, la de hoy.
    [Theory]
    [InlineData("Administrative", "auth.password_reset_by_office.v1", "auth.password-reset.office")]
    [InlineData("Incident", "auth.account_secured.v1", "auth.account-secured")]
    [InlineData("SelfService", "auth.password_reset_requested.v1", "auth.password_reset")]
    [InlineData(null, "auth.password_reset_requested.v1", "auth.password_reset")]
    public async Task The_reset_template_follows_the_origin(string? origin, string eventKey, string templateKey)
    {
        var scribe = new CapturingScribe();
        var gateway = new CapturingGateway();

        await PasswordResetRequestedConsumer.Handle(
            new PasswordResetRequestedIntegrationEvent
            {
                TenantId = Guid.NewGuid(),
                UserId = Guid.NewGuid(),
                Email = "ana@example.com",
                RawToken = "tok",
                ExpiresAtUtc = DateTime.UtcNow.AddHours(24),
                ActorType = "CustomerPortal",
                TenantName = "Acme Tax",
                Origin = origin,
                RequestedByRole = origin is "Administrative" or "Incident" ? "office_administrator" : null,
            },
            gateway,
            scribe,
            Portal,
            TestPlatform.Settings,
            new FakeTenantHostResolver(Host),
            Tokens(),
            FixedRecipientLocale.English,
            new Correlation(),
            CancellationToken.None
        );

        var render = Assert.Single(scribe.Rendered);
        Assert.Equal(eventKey, render.EventKey);
        Assert.Equal($"https://{Host}/portal/client/auth/reset-password/new?token=tok", render.Variables["reset_link"]);
        Assert.Equal("Acme Tax", render.Variables["office"]);
        var request = Assert.Single(gateway.Requests);
        Assert.Equal(templateKey, request.TemplateKey);
        Assert.True(request.Confidential);
    }

    // NOT-04: el enlace con token no viaja por el fanout taxvision-events, va directo a la cola de Postmaster.
    [Fact]
    public async Task Password_reset_email_is_sent_confidential()
    {
        var publisher = new CapturingIntegrationEventPublisher();

        await PasswordResetRequestedConsumer.Handle(
            new PasswordResetRequestedIntegrationEvent
            {
                TenantId = Guid.NewGuid(),
                UserId = Guid.NewGuid(),
                Email = "ana@example.com",
                RawToken = "tok",
                ExpiresAtUtc = DateTime.UtcNow.AddMinutes(30),
                ActorType = "TenantEmployee",
            },
            RealGateway(publisher),
            new CapturingScribe(),
            Portal,
            TestPlatform.Settings,
            new FakeTenantHostResolver(Host),
            Tokens(),
            FixedRecipientLocale.English,
            new Correlation(),
            CancellationToken.None
        );

        AssertOnlyPostmasterQueue(publisher, expected: 1);
    }

    [Fact]
    public async Task Invitation_email_is_sent_confidential()
    {
        var publisher = new CapturingIntegrationEventPublisher();

        await InvitationCreatedConsumer.Handle(
            new InvitationCreatedIntegrationEvent
            {
                TenantId = Guid.NewGuid(),
                InvitationId = Guid.NewGuid(),
                Email = "ana@example.com",
                ActorType = "TenantEmployee",
                RawToken = "tok",
                ExpiresAtUtc = DateTime.UtcNow.AddDays(7),
            },
            RealGateway(publisher),
            new CapturingScribe(),
            Portal,
            TestPlatform.Settings,
            new FakeTenantHostResolver(Host),
            Tokens(),
            FixedRecipientLocale.English,
            new Correlation(),
            CancellationToken.None
        );

        AssertOnlyPostmasterQueue(publisher, expected: 1);
    }

    [Fact]
    public async Task Email_change_confirmation_is_sent_confidential()
    {
        var publisher = new CapturingIntegrationEventPublisher();

        await EmailChangeRequestedConsumer.Handle(
            new EmailChangeRequestedIntegrationEvent
            {
                TenantId = Guid.NewGuid(),
                UserId = Guid.NewGuid(),
                CurrentEmail = "ana@example.com",
                NewEmail = "ana.new@example.com",
                RawToken = "tok",
                ExpiresAtUtc = DateTime.UtcNow.AddHours(1),
                ActorType = "TenantEmployee",
            },
            RealGateway(publisher),
            new CapturingScribe(),
            Portal,
            TestPlatform.Settings,
            new FakeTenantHostResolver(Host),
            Tokens(),
            FixedRecipientLocale.English,
            new Correlation(),
            CancellationToken.None
        );

        var confirmation = Assert.Single(publisher.SentToQueue);
        Assert.Equal(EventBasedEmailDispatchGateway.PostmasterQueue, confirmation.Queue);
        Assert.Equal(
            "ana.new@example.com",
            Assert.IsType<NotificationsEmailSendRequestedIntegrationEvent>(confirmation.Message).To
        );
    }

    // NOT-04 paso 2: el token protegido manda; RawToken queda solo como respaldo de la transición.
    [Fact]
    public async Task Protected_token_is_preferred_over_raw_token()
    {
        var scribe = new CapturingScribe();
        var tenantId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        var codec = Codec();

        await PasswordResetRequestedConsumer.Handle(
            new PasswordResetRequestedIntegrationEvent
            {
                TenantId = tenantId,
                UserId = userId,
                Email = "ana@example.com",
                RawToken = "x",
                ProtectedToken = codec.Protect(
                    AuthTokenPayloadSchemas.PasswordReset,
                    AuthTokenPayloadSchemas.PasswordResetBinding(tenantId, userId),
                    new AuthAccountTokenPayload("protected-tok")
                ),
                ExpiresAtUtc = DateTime.UtcNow.AddMinutes(30),
                ActorType = "TenantEmployee",
            },
            new CapturingGateway(),
            scribe,
            Portal,
            TestPlatform.Settings,
            new FakeTenantHostResolver(Host),
            Tokens(codec),
            FixedRecipientLocale.English,
            new Correlation(),
            CancellationToken.None
        );

        Assert.Equal(
            $"https://{Host}/reset-password?token=protected-tok",
            scribe.Rendered.Single().Variables["reset_link"]
        );
    }

    // Un token protegido de otro usuario no abre: sin RawToken no se envía nada.
    [Fact]
    public async Task Protected_token_bound_to_another_user_is_not_sent()
    {
        var gateway = new CapturingGateway();
        var tenantId = Guid.NewGuid();
        var codec = Codec();

        await PasswordResetRequestedConsumer.Handle(
            new PasswordResetRequestedIntegrationEvent
            {
                TenantId = tenantId,
                UserId = Guid.NewGuid(),
                Email = "ana@example.com",
                RawToken = "",
                ProtectedToken = codec.Protect(
                    AuthTokenPayloadSchemas.PasswordReset,
                    AuthTokenPayloadSchemas.PasswordResetBinding(tenantId, Guid.NewGuid()),
                    new AuthAccountTokenPayload("protected-tok")
                ),
                ExpiresAtUtc = DateTime.UtcNow.AddMinutes(30),
                ActorType = "TenantEmployee",
            },
            gateway,
            new CapturingScribe(),
            Portal,
            TestPlatform.Settings,
            new FakeTenantHostResolver(Host),
            Tokens(codec),
            FixedRecipientLocale.English,
            new Correlation(),
            CancellationToken.None
        );

        Assert.Empty(gateway.Requests);
    }

    private static readonly IProtectedPayloadCodec SharedCodec = Codec();

    private static IProtectedPayloadCodec Codec() =>
        new JsonProtectedPayloadCodec(
            new AesGcmRotatingSecretProtector(
                Options.Create(
                    new RotatingSecretProtectionOptions
                    {
                        MasterKey = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)),
                    }
                )
            )
        );

    private static AuthAccountTokenReader Tokens(IProtectedPayloadCodec? codec = null) =>
        new(codec ?? SharedCodec, NullLogger<AuthAccountTokenReader>.Instance);

    private static EventBasedEmailDispatchGateway RealGateway(CapturingIntegrationEventPublisher publisher) =>
        new(
            publisher,
            new RecordingNotificationLogs(),
            new CountingUnitOfWork(),
            TestDeliveryGates.Open(),
            NullLogger<EventBasedEmailDispatchGateway>.Instance
        );

    private static void AssertOnlyPostmasterQueue(CapturingIntegrationEventPublisher publisher, int expected)
    {
        Assert.DoesNotContain(
            publisher.Published,
            message => message is NotificationsEmailSendRequestedIntegrationEvent
        );
        Assert.Equal(expected, publisher.SentToQueue.Count);
        Assert.All(
            publisher.SentToQueue,
            sent => Assert.Equal(EventBasedEmailDispatchGateway.PostmasterQueue, sent.Queue)
        );
    }

    private sealed record Render(
        string EventKey,
        IReadOnlyDictionary<string, object?> Variables,
        ScribeRenderAudience Audience
    );

    private sealed class CapturingScribe : IScribeRenderClient
    {
        public Task<Result<ScribeRenderedText>> RenderTextAsync(
            string eventKey,
            Guid tenantId,
            IReadOnlyDictionary<string, object?> variables,
            CancellationToken ct = default
        ) => TestDoubles.ScribeTestDefaults.TextUnsupported();

        public List<Render> Rendered { get; } = [];

        public Task<Result<ScribeRenderedEmail>> RenderAsync(
            string eventKey,
            Guid tenantId,
            IReadOnlyDictionary<string, object?> variables,
            CancellationToken ct = default
        ) => RenderAsync(eventKey, tenantId, variables, ScribeRenderAudience.Staff, ct);

        public Task<Result<ScribeRenderedEmail>> RenderAsync(
            string eventKey,
            Guid tenantId,
            IReadOnlyDictionary<string, object?> variables,
            ScribeRenderAudience audience,
            CancellationToken ct = default
        )
        {
            Rendered.Add(new Render(eventKey, variables, audience));
            return Task.FromResult(Result.Success(new ScribeRenderedEmail("subject", "<p>body</p>", "body")));
        }
    }

    private sealed class CapturingGateway : IEmailDispatchGateway
    {
        public List<EmailDispatchRequest> Requests { get; } = [];

        public Task<EmailDispatchResult> QueueEmailAsync(EmailDispatchRequest request, CancellationToken ct = default)
        {
            Requests.Add(request);
            return Task.FromResult(
                new EmailDispatchResult(
                    Guid.NewGuid(),
                    Guid.NewGuid(),
                    NotificationDispatchAttemptStatus.Sent,
                    null,
                    null
                )
            );
        }
    }

    private sealed class Correlation : ICorrelationContext
    {
        public string CorrelationId { get; private set; } = "test";

        public void Set(string correlationId) => CorrelationId = correlationId;

        public IDisposable Push(string correlationId)
        {
            CorrelationId = correlationId;
            return new Scope();
        }

        private sealed class Scope : IDisposable
        {
            public void Dispose() { }
        }
    }
}
