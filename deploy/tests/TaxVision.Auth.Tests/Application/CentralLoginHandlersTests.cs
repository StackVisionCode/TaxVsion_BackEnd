using BuildingBlocks.Common;
using BuildingBlocks.Security;
using BuildingBlocks.Tenancy;
using TaxVision.Auth.Application.Abstractions;
using TaxVision.Auth.Application.CentralLogin.Commands;
using TaxVision.Auth.Application.Users;
using TaxVision.Auth.Application.Users.Commands;
using TaxVision.Auth.Domain.Mfa;
using TaxVision.Auth.Domain.RefreshTokens;
using TaxVision.Auth.Domain.Roles;
using TaxVision.Auth.Domain.Sessions;
using TaxVision.Auth.Domain.TenantDomains;
using TaxVision.Auth.Domain.Tenants;
using TaxVision.Auth.Domain.Users;
using Xunit;

namespace TaxVision.Auth.Tests.Application;

/// <summary>
/// Login central multi-tenant: discover (password contra cada oficina) → handoff (selector/MFA) →
/// from-ticket (canje en el subdominio). Reusa los fakes compartidos de TenantDomainTestDoubles.
/// </summary>
public sealed class CentralLoginHandlersTests
{
    private const string GoodPassword = "correct-horse";

    // --- discover-login ---

    [Fact]
    public async Task Discover_single_office_without_mfa_issues_the_ticket_directly()
    {
        var world = new World();
        var tenantId = world.AddOffice("acme", UserActorType.TenantEmployee);

        var result = await Discover(world, "user@example.com", GoodPassword);

        Assert.True(result.IsSuccess);
        Assert.Equal("acme", result.Value.Subdomain);
        Assert.NotNull(result.Value.Ticket);
        Assert.Null(result.Value.DiscoverySessionRef);
        Assert.Equal(new HandoffTicketPayload(tenantId, world.UserIn(tenantId)), world.Tickets.LastPayload);
    }

    [Fact]
    public async Task Discover_two_offices_returns_the_selector_without_a_ticket()
    {
        var world = new World();
        world.AddOffice("acme", UserActorType.TenantEmployee);
        world.AddOffice("globex", UserActorType.TenantEmployee);

        var result = await Discover(world, "user@example.com", GoodPassword);

        Assert.True(result.IsSuccess);
        Assert.Null(result.Value.Ticket);
        Assert.NotNull(result.Value.DiscoverySessionRef);
        Assert.Equal(2, result.Value.Offices!.Count);
        Assert.Null(world.Tickets.LastPayload);
    }

    [Fact]
    public async Task Discover_single_office_with_confirmed_mfa_returns_the_selector_to_ask_the_code()
    {
        // TenantAdmin CON método TOTP confirmado → hay que pedir código → selector, no vale directo.
        var world = new World();
        world.AddOffice("acme", UserActorType.TenantAdmin, enrollTotp: true);

        var result = await Discover(world, "user@example.com", GoodPassword);

        Assert.True(result.IsSuccess);
        Assert.Null(result.Value.Ticket);
        Assert.NotNull(result.Value.DiscoverySessionRef);
        Assert.True(Assert.Single(result.Value.Offices!).MfaRequired);
    }

    [Fact]
    public async Task Discover_employee_without_the_required_mfa_goes_direct_and_flags_setup_on_exchange()
    {
        // MFA exigido por política pero sin método: se entra (no se bloquea) con flag de enrolar,
        // igual que el login directo. El vale viaja directo y from-ticket devuelve MfaSetupRequired.
        var world = new World();
        var tenantId = world.AddOffice("acme", UserActorType.TenantEmployee);
        var policy = TenantMfaPolicy.CreateDefault(tenantId);
        policy.Update(requireForEmployees: true, requireForCustomerPortal: false, trustedDeviceDays: 30);
        world.Mfa.Policy = policy;

        var discover = await Discover(world, "user@example.com", GoodPassword);
        Assert.True(discover.IsSuccess);
        Assert.NotNull(discover.Value.Ticket);

        var session = await FromTicket(world, discover.Value.Ticket!.Value);
        Assert.True(session.IsSuccess);
        Assert.True(session.Value.MfaSetupRequired);
    }

    [Fact]
    public async Task Discover_admin_without_mfa_goes_direct_and_is_never_asked_to_set_it_up()
    {
        var world = new World();
        world.AddOffice("acme", UserActorType.TenantAdmin);

        var discover = await Discover(world, "user@example.com", GoodPassword);
        var session = await FromTicket(world, discover.Value.Ticket!.Value);

        Assert.True(session.IsSuccess);
        Assert.False(session.Value.MfaSetupRequired);
    }

    [Fact]
    public async Task Discover_without_matches_fails_generic_and_registers_the_ip()
    {
        var world = new World();
        world.AddOffice("acme", UserActorType.TenantEmployee);

        var result = await Discover(world, "user@example.com", "wrong-password");

        Assert.True(result.IsFailure);
        Assert.Equal("Auth.Invalid", result.Error.Code);
        Assert.Equal(1, world.Throttler.Failures);
    }

    [Fact]
    public async Task Discover_tells_the_employee_of_an_unpaid_office_that_it_is_paused()
    {
        var world = new World();
        var paused = world.AddOffice("acme", UserActorType.TenantEmployee);
        world.TenantOf(paused).SetBillingAccess(true, "Suspended");

        var rightPassword = await Discover(world, "user@example.com", GoodPassword);
        var wrongPassword = await Discover(world, "user@example.com", "wrong-password");

        Assert.Equal("Auth.SubscriptionInactive", rightPassword.Error.Code);
        Assert.Equal("Auth.Invalid", wrongPassword.Error.Code);
    }

    [Fact]
    public async Task Discover_lists_the_unpaid_office_of_an_employee_as_paused()
    {
        var world = new World();
        var open = world.AddOffice("acme", UserActorType.TenantEmployee);
        var paused = world.AddOffice("globex", UserActorType.TenantEmployee);
        world.TenantOf(paused).SetBillingAccess(true, "Suspended");

        var result = await Discover(world, "user@example.com", GoodPassword);

        Assert.True(result.IsSuccess);
        Assert.Equal("Available", result.Value.Offices!.Single(o => o.TenantId == open).Availability);
        Assert.Equal("OfficePaused", result.Value.Offices!.Single(o => o.TenantId == paused).Availability);
    }

    [Fact]
    public async Task Discover_wrong_password_in_one_office_does_not_lock_that_account()
    {
        var world = new World();
        var tenantId = world.AddOffice("acme", UserActorType.TenantEmployee);

        await Discover(world, "user@example.com", "wrong-password");

        // El fallo de password NO descuenta el lockout por-cuenta: sólo cuenta el throttle por IP.
        Assert.Equal(0, world.Users.Get(tenantId).FailedLoginCount);
    }

    [Fact]
    public async Task Discover_throttled_ip_is_rejected_before_authenticating()
    {
        var world = new World();
        world.AddOffice("acme", UserActorType.TenantEmployee);
        world.Throttler.RetryAfter = TimeSpan.FromSeconds(42.2);

        var result = await Discover(world, "user@example.com", GoodPassword);

        Assert.True(result.IsFailure);
        Assert.Equal("Auth.LockedOut", result.Error.Code);
        Assert.Equal(43, result.Error.RetryAfterSeconds);
    }

    // --- tope por email (decisión del dueño: 10 fallos cada 5 min, por email y tipo de cuenta) ---

    [Fact]
    public async Task Discover_without_matches_counts_a_failure_for_the_email_of_both_account_kinds()
    {
        var world = new World();
        world.AddOffice("acme", UserActorType.TenantEmployee);

        await Discover(world, "user@example.com", "wrong-password");

        Assert.Equal(1, world.Throttler.EmailFailures[("user@example.com", UserAccountKind.Staff)]);
        Assert.Equal(1, world.Throttler.EmailFailures[("user@example.com", UserAccountKind.Portal)]);
    }

    [Fact]
    public async Task Discover_an_email_with_ten_failures_waits_even_with_the_right_password()
    {
        var world = new World();
        world.AddOffice("acme", UserActorType.TenantEmployee);
        for (var attempt = 0; attempt < FakeLoginThrottler.MaxEmailFailures; attempt++)
            await world.Throttler.RegisterEmailFailureAsync("user@example.com", UserAccountKind.Staff);

        var result = await Discover(world, "user@example.com", GoodPassword, accountKind: UserAccountKind.Staff);

        Assert.True(result.IsFailure);
        Assert.Equal("Auth.LockedOut", result.Error.Code);
        Assert.NotNull(result.Error.RetryAfterSeconds);
    }

    // El mismo email puede tener otra clave en cada oficina: acertar la de una no es un fallo.
    [Fact]
    public async Task Discover_the_password_of_another_office_with_the_same_email_is_not_a_failure()
    {
        var world = new World { Hasher = new PerOfficePasswordHasher() };
        world.AddOffice("acme", UserActorType.TenantEmployee, passwordHash: "acme-pass");
        world.AddOffice("globex", UserActorType.TenantEmployee, passwordHash: "globex-pass");

        var result = await Discover(world, "user@example.com", "globex-pass");

        Assert.True(result.IsSuccess);
        Assert.Equal("globex", result.Value.Subdomain);
        Assert.Empty(world.Throttler.EmailFailures);
    }

    [Fact]
    public async Task Discover_a_good_sign_in_clears_the_failures_of_that_email()
    {
        var world = new World();
        world.AddOffice("acme", UserActorType.TenantEmployee);
        await world.Throttler.RegisterEmailFailureAsync("user@example.com", null);

        await Discover(world, "user@example.com", GoodPassword);

        Assert.Empty(world.Throttler.EmailFailures);
    }

    [Fact]
    public async Task Discover_failures_on_the_client_portal_do_not_block_the_same_email_as_staff()
    {
        var world = new World();
        world.AddOffice("acme", UserActorType.TenantEmployee);
        for (var attempt = 0; attempt < FakeLoginThrottler.MaxEmailFailures; attempt++)
            await world.Throttler.RegisterEmailFailureAsync("user@example.com", UserAccountKind.Portal);

        var result = await Discover(world, "user@example.com", GoodPassword, accountKind: UserAccountKind.Staff);

        Assert.True(result.IsSuccess);
    }

    // El CRM entra al login central sin decir el tipo de cuenta: un ataque por la puerta del cliente (portal o
    // app) no puede dejar fuera al empleado que comparte el email.
    [Fact]
    public async Task Central_sign_in_without_account_kind_is_not_blocked_by_failures_on_the_client_door()
    {
        var world = new World();
        world.AddOffice("acme", UserActorType.TenantEmployee);
        for (var attempt = 0; attempt < FakeLoginThrottler.MaxEmailFailures; attempt++)
            await world.Throttler.RegisterEmailFailureAsync("user@example.com", UserAccountKind.Portal);

        var result = await Discover(world, "user@example.com", GoodPassword);

        Assert.True(result.IsSuccess);
        // Entrar como empleado no limpia el freno del cliente.
        Assert.Equal(
            FakeLoginThrottler.MaxEmailFailures,
            world.Throttler.EmailFailures[("user@example.com", UserAccountKind.Portal)]
        );
    }

    // El tipo frenado se salta: su contraseña no se puede seguir probando por la puerta sin tipo.
    [Fact]
    public async Task A_throttled_account_kind_is_skipped_instead_of_guessed()
    {
        var world = new World();
        world.AddOffice("acme", UserActorType.CustomerPortal);
        for (var attempt = 0; attempt < FakeLoginThrottler.MaxEmailFailures; attempt++)
            await world.Throttler.RegisterEmailFailureAsync("user@example.com", UserAccountKind.Portal);

        var result = await Discover(world, "user@example.com", GoodPassword);

        Assert.True(result.IsFailure);
        Assert.Equal("Auth.Invalid", result.Error.Code);
        Assert.Equal(1, world.Throttler.EmailFailures[("user@example.com", UserAccountKind.Staff)]);
        Assert.Equal(
            FakeLoginThrottler.MaxEmailFailures,
            world.Throttler.EmailFailures[("user@example.com", UserAccountKind.Portal)]
        );
    }

    [Fact]
    public async Task With_every_account_kind_throttled_the_central_sign_in_waits()
    {
        var world = new World();
        world.AddOffice("acme", UserActorType.TenantEmployee);
        for (var attempt = 0; attempt < FakeLoginThrottler.MaxEmailFailures; attempt++)
            await world.Throttler.RegisterEmailFailureAsync("user@example.com", null);

        var result = await Discover(world, "user@example.com", GoodPassword);

        Assert.True(result.IsFailure);
        Assert.Equal("Auth.LockedOut", result.Error.Code);
        Assert.NotNull(result.Error.RetryAfterSeconds);
    }

    // --- handoff ---

    [Fact]
    public async Task Handoff_valid_choice_issues_the_ticket_and_consumes_the_session()
    {
        var world = new World();
        var a = world.AddOffice("acme", UserActorType.TenantEmployee);
        world.AddOffice("globex", UserActorType.TenantEmployee);
        var discover = await Discover(world, "user@example.com", GoodPassword);
        var sessionRef = discover.Value.DiscoverySessionRef!.Value;

        var result = await Handoff(world, sessionRef, a);

        Assert.True(result.IsSuccess);
        Assert.Equal("acme", result.Value.Subdomain);
        Assert.NotEqual(Guid.Empty, result.Value.Ticket);
        Assert.False(world.Sessions.Contains(sessionRef));
    }

    [Fact]
    public async Task Handoff_tenant_outside_the_authenticated_set_is_rejected()
    {
        var world = new World();
        world.AddOffice("acme", UserActorType.TenantEmployee);
        world.AddOffice("globex", UserActorType.TenantEmployee);
        var discover = await Discover(world, "user@example.com", GoodPassword);
        var sessionRef = discover.Value.DiscoverySessionRef!.Value;

        var result = await Handoff(world, sessionRef, Guid.NewGuid());

        Assert.True(result.IsFailure);
        Assert.Equal("Auth.HandoffInvalid", result.Error.Code);
    }

    [Fact]
    public async Task Handoff_expired_session_is_rejected()
    {
        var world = new World();
        var result = await Handoff(world, Guid.NewGuid(), Guid.NewGuid());

        Assert.True(result.IsFailure);
        Assert.Equal("Auth.HandoffInvalid", result.Error.Code);
    }

    [Fact]
    public async Task Handoff_mfa_office_without_code_is_rejected_and_keeps_the_session()
    {
        var world = new World();
        // Admin CON método → el handoff exige código; sin él, falla y conserva la sesión.
        var admin = world.AddOffice("acme", UserActorType.TenantAdmin, enrollTotp: true);
        var discover = await Discover(world, "user@example.com", GoodPassword);
        var sessionRef = discover.Value.DiscoverySessionRef!.Value;

        var result = await Handoff(world, sessionRef, admin, mfaCode: null);

        Assert.True(result.IsFailure);
        Assert.Equal("Auth.MfaInvalid", result.Error.Code);
        // Peek, no consume: el usuario puede reintentar con el código dentro de la ventana.
        Assert.True(world.Sessions.Contains(sessionRef));
    }

    [Fact]
    public async Task Handoff_mfa_office_with_valid_code_issues_the_ticket()
    {
        var world = new World();
        var admin = world.AddOffice("acme", UserActorType.TenantAdmin, enrollTotp: true);
        var discover = await Discover(world, "user@example.com", GoodPassword);
        var sessionRef = discover.Value.DiscoverySessionRef!.Value;

        var result = await Handoff(world, sessionRef, admin, mfaCode: "valid-totp");

        Assert.True(result.IsSuccess);
        Assert.Equal("acme", result.Value.Subdomain);
        Assert.False(world.Sessions.Contains(sessionRef));
    }

    // --- dispositivo de confianza en el login central ---

    /// <summary>
    /// El recorrido completo: se marca el equipo al resolver el código, el canje devuelve el token,
    /// y en el siguiente login ese token evita el segundo factor. Antes esto solo existía en el
    /// login clásico, que el CRM dejó de usar.
    /// </summary>
    [Fact]
    public async Task Remembering_the_device_returns_a_token_that_skips_mfa_next_time()
    {
        var world = new World();
        var admin = world.AddOffice("acme", UserActorType.TenantAdmin, enrollTotp: true);
        var discover = await Discover(world, "user@example.com", GoodPassword);
        var handoff = await Handoff(
            world,
            discover.Value.DiscoverySessionRef!.Value,
            admin,
            mfaCode: "valid-totp",
            rememberDevice: true
        );

        var session = await FromTicket(world, handoff.Value.Ticket);

        Assert.True(session.IsSuccess);
        // El login central (otro origen) recibe el token al resolver el código; el canje en la oficina
        // devuelve el mismo: un solo dispositivo, guardado en los dos orígenes.
        Assert.False(string.IsNullOrWhiteSpace(handoff.Value.DeviceToken));
        Assert.Equal(handoff.Value.DeviceToken, session.Value.DeviceToken);
        Assert.Single(world.Mfa.AddedDevices);

        // Segundo login desde la entrada central: una sola oficina y ya sin reto → vale directo.
        var again = await Discover(world, "user@example.com", GoodPassword, handoff.Value.DeviceToken);

        Assert.NotNull(again.Value.Ticket);
        Assert.Null(again.Value.DiscoverySessionRef);
    }

    [Fact]
    public async Task Without_remembering_no_device_is_created()
    {
        var world = new World();
        var admin = world.AddOffice("acme", UserActorType.TenantAdmin, enrollTotp: true);
        var discover = await Discover(world, "user@example.com", GoodPassword);

        var handoff = await Handoff(world, discover.Value.DiscoverySessionRef!.Value, admin, mfaCode: "valid-totp");
        var session = await FromTicket(world, handoff.Value.Ticket);

        Assert.Null(handoff.Value.DeviceToken);
        Assert.Null(session.Value.DeviceToken);
        Assert.Empty(world.Mfa.AddedDevices);
    }

    [Fact]
    public async Task An_unknown_device_token_does_not_skip_mfa()
    {
        // Un token inventado no puede saltarse el segundo factor: si lo hiciera, bastaría con
        // mandar cualquier cosa en el campo.
        var world = new World();
        world.AddOffice("acme", UserActorType.TenantAdmin, enrollTotp: true);

        var discover = await Discover(world, "user@example.com", GoodPassword, "no-existe");

        Assert.Null(discover.Value.Ticket);
        Assert.NotNull(discover.Value.DiscoverySessionRef);
        Assert.True(discover.Value.Offices!.Single().MfaRequired);
    }

    // --- from-ticket ---

    [Fact]
    public async Task FromTicket_valid_ticket_returns_session_tokens()
    {
        var world = new World();
        var tenantId = world.AddOffice("acme", UserActorType.TenantEmployee);
        var ticket = await world.Tickets.IssueAsync(new HandoffTicketPayload(tenantId, world.UserIn(tenantId)));

        var result = await FromTicket(world, ticket);

        Assert.True(result.IsSuccess);
        Assert.Equal("access", result.Value.AccessToken);
        Assert.Equal("refresh", result.Value.RefreshToken);
        Assert.False(result.Value.MfaSetupRequired);
    }

    [Fact]
    public async Task FromTicket_consumed_or_unknown_ticket_is_rejected()
    {
        var world = new World();
        world.AddOffice("acme", UserActorType.TenantEmployee);

        var result = await FromTicket(world, Guid.NewGuid());

        Assert.True(result.IsFailure);
        Assert.Equal("Auth.HandoffInvalid", result.Error.Code);
    }

    [Fact]
    public async Task FromTicket_same_ticket_twice_second_is_rejected()
    {
        // Anti-replay: el vale es de un solo uso (GETDEL). El segundo canje no encuentra el payload.
        var world = new World();
        var tenantId = world.AddOffice("acme", UserActorType.TenantEmployee);
        var ticket = await world.Tickets.IssueAsync(new HandoffTicketPayload(tenantId, world.UserIn(tenantId)));

        var first = await FromTicket(world, ticket);
        var second = await FromTicket(world, ticket);

        Assert.True(first.IsSuccess);
        Assert.True(second.IsFailure);
        Assert.Equal("Auth.HandoffInvalid", second.Error.Code);
    }

    [Fact]
    public async Task FromTicket_of_an_account_secured_after_the_password_is_rejected()
    {
        var world = new World();
        var tenantId = world.AddOffice("acme", UserActorType.TenantEmployee);
        var ticket = await world.Tickets.IssueAsync(new HandoffTicketPayload(tenantId, world.UserIn(tenantId)));
        world.Users.Get(tenantId).Secure();

        var result = await FromTicket(world, ticket);

        Assert.True(result.IsFailure);
        Assert.Equal("Auth.HandoffInvalid", result.Error.Code);
    }

    // --- PlatformAdmin fuera del login central ---

    [Fact]
    public async Task Discover_platform_admin_is_refused_before_mfa_exactly_like_a_wrong_password()
    {
        // Ni código MFA ni pista: la respuesta (y el freno por IP) es la de credenciales inválidas.
        var world = new World();
        world.AddOffice("platform", UserActorType.PlatformAdmin, enrollTotp: true);

        var result = await Discover(world, "user@example.com", GoodPassword);

        Assert.True(result.IsFailure);
        Assert.Equal("Auth.Invalid", result.Error.Code);
        Assert.Null(world.Tickets.LastPayload);
        Assert.Equal(1, world.Throttler.Failures);
    }

    [Fact]
    public async Task Discover_platform_admin_with_a_wrong_password_stays_generic()
    {
        var world = new World();
        world.AddOffice("platform", UserActorType.PlatformAdmin);

        var result = await Discover(world, "user@example.com", "wrong");

        Assert.Equal("Auth.Invalid", result.Error.Code);
    }

    [Fact]
    public async Task Discover_platform_admin_who_also_works_in_an_office_only_enters_the_office()
    {
        var world = new World();
        world.AddOffice("platform", UserActorType.PlatformAdmin, enrollTotp: true);
        var officeId = world.AddOffice("acme", UserActorType.TenantEmployee);

        var result = await Discover(world, "user@example.com", GoodPassword);

        Assert.True(result.IsSuccess);
        Assert.Equal("acme", result.Value.Subdomain);
        Assert.Equal(new HandoffTicketPayload(officeId, world.UserIn(officeId)), world.Tickets.LastPayload);
    }

    [Fact]
    public async Task Discover_on_the_landing_also_refuses_the_platform_admin()
    {
        var world = new World();
        world.AddOffice("platform", UserActorType.PlatformAdmin);

        var result = await Discover(world, "user@example.com", GoodPassword, surface: SessionSurface.Account);

        Assert.Equal("Auth.Invalid", result.Error.Code);
    }

    [Fact]
    public async Task Discover_from_the_client_portal_never_considers_staff_accounts()
    {
        // El portal pide solo cuentas Portal: el PlatformAdmin (cuenta de personal) ni se evalúa.
        var world = new World();
        world.AddOffice("platform", UserActorType.PlatformAdmin);

        var result = await Discover(world, "user@example.com", GoodPassword, accountKind: UserAccountKind.Portal);

        Assert.Equal("Auth.Invalid", result.Error.Code);
    }

    [Fact]
    public async Task Discover_an_office_account_changed_by_hand_to_platform_admin_is_refused_too()
    {
        // Cuenta de oficina con ActorType cambiado a mano en la base (se repara con restore-tenant-admin).
        var world = new World();
        var officeId = world.AddOffice("acme", UserActorType.TenantAdmin);
        var user = world.Users.Get(officeId);
        typeof(User).GetProperty(nameof(User.ActorType))!.SetValue(user, UserActorType.PlatformAdmin);

        var result = await Discover(world, "user@example.com", GoodPassword);

        Assert.Equal("Auth.Invalid", result.Error.Code);
        Assert.Null(world.Tickets.LastPayload);
    }

    [Fact]
    public async Task FromTicket_of_a_platform_admin_is_refused()
    {
        var world = new World();
        var tenantId = world.AddOffice("platform", UserActorType.PlatformAdmin);
        var ticket = await world.Tickets.IssueAsync(new HandoffTicketPayload(tenantId, world.UserIn(tenantId)));

        var result = await FromTicket(world, ticket);

        Assert.True(result.IsFailure);
        Assert.Equal("Auth.HandoffInvalid", result.Error.Code);
    }

    // --- login móvil (MobileSignIn): un caso de uso, sesión con superficie Mobile, solo cuentas del portal ---

    private const string ClientEmail = "client@example.com";

    [Fact]
    public async Task Mobile_credentials_return_the_offices_even_when_there_is_only_one()
    {
        var world = new World();
        var tenantId = world.AddOffice("acme", UserActorType.CustomerPortal, ClientEmail);

        var result = await MobileSignIn(world, new MobileSignInCommand(ClientEmail, GoodPassword));

        Assert.True(result.IsSuccess);
        Assert.True(result.Value.RequiresTenantSelection);
        Assert.NotNull(result.Value.DiscoverySessionRef);
        Assert.Equal(tenantId, Assert.Single(result.Value.Offices).TenantId);
        Assert.Null(result.Value.AccessToken);
        Assert.Empty(world.Issuer.Started);
    }

    [Fact]
    public async Task Mobile_choosing_an_office_starts_a_mobile_session_for_that_client()
    {
        var world = new World();
        var tenantId = world.AddOffice("acme", UserActorType.CustomerPortal, ClientEmail);
        var selection = await MobileSignIn(world, new MobileSignInCommand(ClientEmail, GoodPassword));

        var result = await MobileSignIn(
            world,
            new MobileSignInCommand(TenantId: tenantId, DiscoverySessionRef: selection.Value.DiscoverySessionRef)
        );

        Assert.True(result.IsSuccess);
        Assert.Equal("access", result.Value.AccessToken);
        Assert.Equal((world.UserIn(tenantId), SessionSurface.Mobile), Assert.Single(world.Issuer.Started));
        Assert.False(world.Sessions.Contains(selection.Value.DiscoverySessionRef!.Value));
    }

    [Fact]
    public async Task Mobile_with_the_office_in_the_first_request_signs_in_at_once()
    {
        var world = new World();
        var tenantId = world.AddOffice("acme", UserActorType.CustomerPortal, ClientEmail);

        var result = await MobileSignIn(world, new MobileSignInCommand(ClientEmail, GoodPassword, tenantId));

        Assert.Equal("access", result.Value.AccessToken);
        Assert.Equal(SessionSurface.Mobile, Assert.Single(world.Issuer.Started).Surface);
    }

    // F4-L6: con cambio obligatorio la app recibe el flag y el link del portal de la oficina (sin fallback).
    [Fact]
    public async Task Mobile_a_required_change_returns_the_flag_and_the_portal_url_of_the_primary_host()
    {
        var world = new World();
        var tenantId = world.AddOffice("acme", UserActorType.CustomerPortal, ClientEmail);
        world.Domains.Seed(
            TenantDomain
                .CreateSubdomain(
                    tenantId,
                    SubdomainSlug.FromAccepted("acme").Value,
                    "taxoffix.test",
                    Guid.NewGuid(),
                    DateTime.UtcNow
                )
                .Value
        );
        (await world.Users.GetByIdAsync(world.UserIn(tenantId)))!.RequireChange();

        var result = await MobileSignIn(world, new MobileSignInCommand(ClientEmail, GoodPassword, tenantId));

        Assert.True(result.Value.PasswordChangeRequired);
        Assert.Equal("https://acme.taxoffix.test/portal/client/auth/login", result.Value.PortalUrl);
    }

    [Fact]
    public async Task Mobile_a_required_change_without_an_active_subdomain_has_no_portal_url()
    {
        var world = new World();
        var tenantId = world.AddOffice("acme", UserActorType.CustomerPortal, ClientEmail);
        (await world.Users.GetByIdAsync(world.UserIn(tenantId)))!.RequireChange();

        var result = await MobileSignIn(world, new MobileSignInCommand(ClientEmail, GoodPassword, tenantId));

        Assert.True(result.Value.PasswordChangeRequired);
        Assert.Null(result.Value.PortalUrl);
    }

    [Fact]
    public async Task Mobile_a_normal_sign_in_has_no_flag_and_no_portal_url()
    {
        var world = new World();
        var tenantId = world.AddOffice("acme", UserActorType.CustomerPortal, ClientEmail);

        var result = await MobileSignIn(world, new MobileSignInCommand(ClientEmail, GoodPassword, tenantId));

        Assert.False(result.Value.PasswordChangeRequired);
        Assert.Null(result.Value.PortalUrl);
    }

    [Fact]
    public async Task Mobile_never_signs_in_a_staff_account()
    {
        var world = new World();
        world.AddOffice("acme", UserActorType.TenantEmployee, ClientEmail);

        var result = await MobileSignIn(world, new MobileSignInCommand(ClientEmail, GoodPassword));

        Assert.Equal("Auth.Invalid", result.Error.Code);
    }

    [Fact]
    public async Task Mobile_an_office_outside_the_authenticated_set_is_rejected()
    {
        var world = new World();
        world.AddOffice("acme", UserActorType.CustomerPortal, ClientEmail);
        var selection = await MobileSignIn(world, new MobileSignInCommand(ClientEmail, GoodPassword));

        var result = await MobileSignIn(
            world,
            new MobileSignInCommand(TenantId: Guid.NewGuid(), DiscoverySessionRef: selection.Value.DiscoverySessionRef)
        );

        Assert.Equal("Auth.HandoffInvalid", result.Error.Code);
        Assert.Empty(world.Issuer.Started);
    }

    // Una referencia del login web puede traer oficinas de staff: la app nunca abre una sesión de staff.
    [Fact]
    public async Task Mobile_a_reference_with_a_staff_office_is_rejected()
    {
        var world = new World();
        var tenantId = world.AddOffice("acme", UserActorType.TenantEmployee, ClientEmail);
        var reference = await world.Sessions.StoreAsync(
            new DiscoverySession([
                new DiscoveredOffice(tenantId, world.UserIn(tenantId), false, false, UserAccountKind.Staff),
            ])
        );

        var result = await MobileSignIn(
            world,
            new MobileSignInCommand(TenantId: tenantId, DiscoverySessionRef: reference)
        );

        Assert.Equal("Auth.HandoffInvalid", result.Error.Code);
        Assert.Empty(world.Issuer.Started);
    }

    // --- app del CRM: mismo caso de uso, cuentas de staff y superficie CrmMobile ---

    private static MobileSignInCommand CrmSignIn(Guid? tenantId = null) =>
        new(ClientEmail, GoodPassword, tenantId, Surface: SessionSurface.CrmMobile);

    [Theory]
    [InlineData(UserActorType.TenantEmployee)]
    [InlineData(UserActorType.TenantAdmin)]
    public async Task Crm_app_signs_in_office_staff_with_its_own_surface(UserActorType actor)
    {
        var world = new World();
        var tenantId = world.AddOffice("acme", actor, ClientEmail);

        var result = await MobileSignIn(world, CrmSignIn(tenantId));

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Code : null);
        Assert.Equal((world.UserIn(tenantId), SessionSurface.CrmMobile), Assert.Single(world.Issuer.Started));
    }

    [Fact]
    public async Task Crm_app_never_signs_in_a_client_account()
    {
        var world = new World();
        world.AddOffice("acme", UserActorType.CustomerPortal, ClientEmail);

        var result = await MobileSignIn(world, CrmSignIn());

        Assert.Equal("Auth.Invalid", result.Error.Code);
        Assert.Empty(world.Issuer.Started);
    }

    [Fact]
    public async Task Crm_app_never_signs_in_a_platform_admin()
    {
        var world = new World();
        world.AddOffice("platform", UserActorType.PlatformAdmin, ClientEmail);

        var result = await MobileSignIn(world, CrmSignIn());

        Assert.Equal("Auth.Invalid", result.Error.Code);
        Assert.Empty(world.Issuer.Started);
    }

    // Encendida por defecto, pero un false explícito de Subscription cierra la app para esa oficina.
    [Fact]
    public async Task Crm_app_respects_an_explicit_false()
    {
        var world = new World();
        var tenantId = world.AddOffice("acme", UserActorType.TenantEmployee, ClientEmail);
        world.PlanLimits.Set(tenantId, crmMobile: false);

        var result = await MobileSignIn(world, CrmSignIn(tenantId));

        Assert.True(result.IsFailure);
        Assert.Empty(world.Issuer.Started);
    }

    // Una referencia del login de la app del cliente no sirve para entrar al CRM (y al revés).
    [Fact]
    public async Task Crm_app_rejects_a_reference_with_a_client_office()
    {
        var world = new World();
        var tenantId = world.AddOffice("acme", UserActorType.CustomerPortal, ClientEmail);
        var selection = await MobileSignIn(world, new MobileSignInCommand(ClientEmail, GoodPassword));

        var result = await MobileSignIn(
            world,
            new MobileSignInCommand(
                TenantId: tenantId,
                DiscoverySessionRef: selection.Value.DiscoverySessionRef,
                Surface: SessionSurface.CrmMobile
            )
        );

        Assert.Equal("Auth.HandoffInvalid", result.Error.Code);
        Assert.Empty(world.Issuer.Started);
    }

    [Fact]
    public async Task The_sign_in_use_case_refuses_a_surface_without_an_app()
    {
        var world = new World();
        world.AddOffice("acme", UserActorType.PlatformAdmin, ClientEmail);

        var result = await MobileSignIn(
            world,
            new MobileSignInCommand(ClientEmail, GoodPassword, Surface: SessionSurface.SupportMobile)
        );

        Assert.Equal("Auth.SurfaceNotSupported", result.Error.Code);
    }

    // --- tope de intentos del código MFA: por cuenta, porque la contraseña ya se validó para ese usuario ---

    [Fact]
    public async Task Handoff_wrong_mfa_codes_lock_the_account_and_then_even_the_right_code_waits()
    {
        var world = new World();
        var admin = world.AddOffice("acme", UserActorType.TenantAdmin, enrollTotp: true);
        var sessionRef = (await Discover(world, "user@example.com", GoodPassword)).Value.DiscoverySessionRef!.Value;

        for (var attempt = 0; attempt < LockoutPolicy.MaxFailedAttempts; attempt++)
            Assert.Equal("Auth.MfaInvalid", (await Handoff(world, sessionRef, admin, mfaCode: "wrong")).Error.Code);

        var result = await Handoff(world, sessionRef, admin, mfaCode: "valid-totp");

        Assert.True(result.IsFailure);
        Assert.Equal("Auth.LockedOut", result.Error.Code);
        Assert.NotNull(result.Error.RetryAfterSeconds);
        Assert.Null(world.Tickets.LastPayload);
    }

    [Fact]
    public async Task Handoff_the_right_code_clears_earlier_mfa_failures()
    {
        var world = new World();
        var admin = world.AddOffice("acme", UserActorType.TenantAdmin, enrollTotp: true);
        var sessionRef = (await Discover(world, "user@example.com", GoodPassword)).Value.DiscoverySessionRef!.Value;
        await Handoff(world, sessionRef, admin, mfaCode: "wrong");
        await Handoff(world, sessionRef, admin, mfaCode: "wrong");

        var result = await Handoff(world, sessionRef, admin, mfaCode: "valid-totp");

        Assert.True(result.IsSuccess);
        Assert.False((await world.Users.GetByIdAsync(world.UserIn(admin)))!.HasLoginFailures);
    }

    [Fact]
    public async Task Mobile_wrong_mfa_codes_lock_the_account_and_then_even_the_right_code_waits()
    {
        var world = new World();
        var tenantId = world.AddOffice("acme", UserActorType.CustomerPortal, ClientEmail, enrollTotp: true);
        world.Mfa.Policy = RequireMfaForClients(tenantId);
        var reference = (await MobileSignIn(world, new MobileSignInCommand(ClientEmail, GoodPassword)))
            .Value
            .DiscoverySessionRef;
        MobileSignInCommand WithCode(string code) =>
            new(TenantId: tenantId, DiscoverySessionRef: reference, MfaCode: code);

        for (var attempt = 0; attempt < LockoutPolicy.MaxFailedAttempts; attempt++)
            Assert.Equal("Auth.MfaInvalid", (await MobileSignIn(world, WithCode("wrong"))).Error.Code);

        var result = await MobileSignIn(world, WithCode("valid-totp"));

        Assert.True(result.IsFailure);
        Assert.Equal("Auth.LockedOut", result.Error.Code);
        Assert.Empty(world.Issuer.Started);
    }

    // Bloqueada la cuenta, una nueva vuelta con la contraseña tampoco entra (ni revela por qué).
    [Fact]
    public async Task Mobile_a_locked_account_does_not_match_a_new_sign_in()
    {
        var world = new World();
        var tenantId = world.AddOffice("acme", UserActorType.CustomerPortal, ClientEmail, enrollTotp: true);
        world.Mfa.Policy = RequireMfaForClients(tenantId);
        var reference = (await MobileSignIn(world, new MobileSignInCommand(ClientEmail, GoodPassword)))
            .Value
            .DiscoverySessionRef;
        for (var attempt = 0; attempt < LockoutPolicy.MaxFailedAttempts; attempt++)
            await MobileSignIn(
                world,
                new MobileSignInCommand(TenantId: tenantId, DiscoverySessionRef: reference, MfaCode: "wrong")
            );

        var result = await MobileSignIn(world, new MobileSignInCommand(ClientEmail, GoodPassword));

        Assert.True(result.IsFailure);
        Assert.Equal("Auth.Invalid", result.Error.Code);
    }

    [Fact]
    public async Task Mobile_an_office_asking_for_mfa_without_the_code_keeps_the_reference_to_retry()
    {
        var world = new World();
        var tenantId = world.AddOffice("acme", UserActorType.CustomerPortal, ClientEmail, enrollTotp: true);
        world.Mfa.Policy = RequireMfaForClients(tenantId);
        var selection = await MobileSignIn(world, new MobileSignInCommand(ClientEmail, GoodPassword));

        var result = await MobileSignIn(
            world,
            new MobileSignInCommand(TenantId: tenantId, DiscoverySessionRef: selection.Value.DiscoverySessionRef)
        );

        Assert.Equal("Auth.MfaInvalid", result.Error.Code);
        Assert.True(world.Sessions.Contains(selection.Value.DiscoverySessionRef!.Value));
    }

    [Fact]
    public async Task Mobile_an_office_asking_for_mfa_with_a_valid_code_signs_in()
    {
        var world = new World();
        var tenantId = world.AddOffice("acme", UserActorType.CustomerPortal, ClientEmail, enrollTotp: true);
        world.Mfa.Policy = RequireMfaForClients(tenantId);
        var selection = await MobileSignIn(world, new MobileSignInCommand(ClientEmail, GoodPassword));

        var result = await MobileSignIn(
            world,
            new MobileSignInCommand(
                TenantId: tenantId,
                DiscoverySessionRef: selection.Value.DiscoverySessionRef,
                MfaCode: "valid-totp"
            )
        );

        Assert.Equal("access", result.Value.AccessToken);
    }

    [Fact]
    public async Task Mobile_wrong_password_counts_a_failure_for_the_client_email_only()
    {
        var world = new World();
        world.AddOffice("acme", UserActorType.CustomerPortal, ClientEmail);

        await MobileSignIn(world, new MobileSignInCommand(ClientEmail, "wrong-password"));

        Assert.Equal(1, world.Throttler.Failures);
        Assert.Equal(1, world.Throttler.EmailFailures[(ClientEmail, UserAccountKind.Portal)]);
        Assert.False(world.Throttler.EmailFailures.ContainsKey((ClientEmail, UserAccountKind.Staff)));
    }

    [Fact]
    public async Task Mobile_a_client_email_with_ten_failures_waits()
    {
        var world = new World();
        world.AddOffice("acme", UserActorType.CustomerPortal, ClientEmail);
        for (var attempt = 0; attempt < FakeLoginThrottler.MaxEmailFailures; attempt++)
            await world.Throttler.RegisterEmailFailureAsync(ClientEmail, UserAccountKind.Portal);

        var result = await MobileSignIn(world, new MobileSignInCommand(ClientEmail, GoodPassword));

        Assert.Equal("Auth.LockedOut", result.Error.Code);
    }

    [Fact]
    public async Task Mobile_without_credentials_or_reference_asks_for_them()
    {
        var result = await MobileSignIn(new World(), new MobileSignInCommand(ClientEmail));

        Assert.Equal("Auth.MobileCredentialsRequired", result.Error.Code);
    }

    [Fact]
    public async Task Mobile_a_reference_without_the_office_asks_for_it()
    {
        var result = await MobileSignIn(new World(), new MobileSignInCommand(DiscoverySessionRef: Guid.NewGuid()));

        Assert.Equal("Auth.MobileTenantRequired", result.Error.Code);
    }

    // --- Inv. 05: selector con disponibilidad (APP-PC), siempre tras la contraseña ---

    [Fact]
    public async Task Mobile_selector_marks_the_office_without_the_app_and_keeps_the_other_available()
    {
        var world = new World();
        var withApp = world.AddOffice("acme", UserActorType.CustomerPortal, ClientEmail);
        var withoutApp = world.AddOffice("globex", UserActorType.CustomerPortal, ClientEmail);
        world.PlanLimits.Set(withoutApp, clientMobile: false, lostAtUtc: DateTime.UtcNow.AddDays(-40));

        var result = await MobileSignIn(world, new MobileSignInCommand(ClientEmail, GoodPassword));

        Assert.True(result.IsSuccess);
        var available = result.Value.Offices.Single(o => o.TenantId == withApp);
        var blocked = result.Value.Offices.Single(o => o.TenantId == withoutApp);
        Assert.Equal("Available", available.Availability);
        Assert.Equal("ApplicationNotIncluded", blocked.Availability);
        Assert.Equal("client_portal", blocked.AlternativeApplication);
    }

    [Fact]
    public async Task Mobile_a_single_office_without_the_app_is_refused_directly_with_the_business_code()
    {
        var world = new World();
        var tenantId = world.AddOffice("acme", UserActorType.CustomerPortal, ClientEmail);
        world.PlanLimits.Set(tenantId, clientMobile: false, lostAtUtc: DateTime.UtcNow.AddDays(-40));

        var result = await MobileSignIn(world, new MobileSignInCommand(ClientEmail, GoodPassword));

        Assert.Equal("Auth.ApplicationAccessNotIncluded", result.Error.Code);
        Assert.Equal("client_mobile", result.Error.Params!["application"]);
    }

    [Fact]
    public async Task Mobile_round_two_with_an_unavailable_office_is_refused_without_checking_the_code()
    {
        var world = new World();
        world.AddOffice("acme", UserActorType.CustomerPortal, ClientEmail);
        var withoutApp = world.AddOffice("globex", UserActorType.CustomerPortal, ClientEmail, enrollTotp: true);
        world.Mfa.Policy = RequireMfaForClients(withoutApp);
        world.PlanLimits.Set(withoutApp, clientMobile: false, lostAtUtc: DateTime.UtcNow.AddDays(-40));
        var selection = await MobileSignIn(world, new MobileSignInCommand(ClientEmail, GoodPassword));

        var result = await MobileSignIn(
            world,
            new MobileSignInCommand(
                TenantId: withoutApp,
                DiscoverySessionRef: selection.Value.DiscoverySessionRef,
                MfaCode: "wrong"
            )
        );

        Assert.Equal("Auth.ApplicationAccessNotIncluded", result.Error.Code);
        Assert.False((await world.Users.GetByIdAsync(world.UserIn(withoutApp)))!.HasLoginFailures);
        Assert.Empty(world.Issuer.Started);
    }

    [Fact]
    public async Task Mobile_an_office_paused_for_billing_shows_up_paused_and_cannot_be_chosen()
    {
        var world = new World();
        world.AddOffice("acme", UserActorType.CustomerPortal, ClientEmail);
        var paused = world.AddOffice("globex", UserActorType.CustomerPortal, ClientEmail);
        world.TenantOf(paused).SetBillingAccess(true, "Suspended");

        var selection = await MobileSignIn(world, new MobileSignInCommand(ClientEmail, GoodPassword));
        var chosen = await MobileSignIn(
            world,
            new MobileSignInCommand(TenantId: paused, DiscoverySessionRef: selection.Value.DiscoverySessionRef)
        );

        Assert.Equal("OfficePaused", selection.Value.Offices.Single(o => o.TenantId == paused).Availability);
        Assert.Equal("Auth.SubscriptionInactive", chosen.Error.Code);
    }

    [Fact]
    public async Task Mobile_an_office_in_grace_signs_in_and_tells_when_the_grace_ends()
    {
        var world = new World();
        var tenantId = world.AddOffice("acme", UserActorType.CustomerPortal, ClientEmail);
        var lostAt = DateTime.UtcNow.AddDays(-10);
        world.PlanLimits.Set(tenantId, clientMobile: false, lostAtUtc: lostAt);

        var selection = await MobileSignIn(world, new MobileSignInCommand(ClientEmail, GoodPassword));
        var signedIn = await MobileSignIn(
            world,
            new MobileSignInCommand(TenantId: tenantId, DiscoverySessionRef: selection.Value.DiscoverySessionRef)
        );

        var office = Assert.Single(selection.Value.Offices);
        Assert.Equal("Grace", office.Availability);
        Assert.Equal(lostAt.AddDays(30), office.GraceEndsAtUtc);
        Assert.True(signedIn.IsSuccess);
        Assert.Equal("client_mobile", signedIn.Value.ApplicationAccess!.Application);
        Assert.Equal("Grace", signedIn.Value.ApplicationAccess.State);
        Assert.NotNull(signedIn.Value.SessionExpiresAtUtc);
        Assert.True(signedIn.Value.SessionExpiresAtUtc > DateTime.UtcNow.AddDays(89));
    }

    [Fact]
    public async Task Portal_discover_with_a_single_office_without_the_portal_is_refused_with_the_business_code()
    {
        var world = new World();
        var tenantId = world.AddOffice("acme", UserActorType.CustomerPortal);
        world.PlanLimits.Set(tenantId, clientPortal: false, clientMobile: false);

        var result = await Discover(world, "user@example.com", GoodPassword, accountKind: UserAccountKind.Portal);

        Assert.Equal("Auth.ApplicationAccessNotIncluded", result.Error.Code);
        Assert.Null(world.Tickets.LastPayload);
    }

    [Fact]
    public async Task Portal_discover_marks_the_office_without_the_portal_in_the_selector()
    {
        var world = new World();
        world.AddOffice("acme", UserActorType.CustomerPortal);
        var withoutPortal = world.AddOffice("globex", UserActorType.CustomerPortal);
        world.PlanLimits.Set(
            withoutPortal,
            clientPortal: false,
            clientMobile: false,
            lostAtUtc: DateTime.UtcNow.AddDays(-40)
        );

        var result = await Discover(world, "user@example.com", GoodPassword, accountKind: UserAccountKind.Portal);
        var chosen = await Handoff(world, result.Value.DiscoverySessionRef!.Value, withoutPortal);

        var office = result.Value.Offices!.Single(o => o.TenantId == withoutPortal);
        Assert.Equal("ApplicationNotIncluded", office.Availability);
        Assert.Null(office.AlternativeApplication);
        Assert.Equal("Auth.ApplicationAccessNotIncluded", chosen.Error.Code);
    }

    private static TenantMfaPolicy RequireMfaForClients(Guid tenantId)
    {
        var policy = TenantMfaPolicy.CreateDefault(tenantId);
        policy.Update(requireForEmployees: false, requireForCustomerPortal: true, trustedDeviceDays: 30);
        return policy;
    }

    // --- drivers ---

    private static Task<BuildingBlocks.Results.Result<MobileSignInResponse>> MobileSignIn(
        World world,
        MobileSignInCommand command
    ) =>
        MobileSignInHandler.Handle(
            command,
            world.Users,
            world.Tenants,
            world.Hasher,
            world.Mfa,
            world.Sessions,
            world.Totp,
            world.Protector,
            world.SecureTokens,
            world.Throttler,
            world.Roles,
            world.Issuer,
            new EmptyUserSessionRepository(),
            new NoopSessionTakeoverTicketStore(),
            new FakeSessionLifetimeGate(),
            new FakeAuthAuditWriter(),
            new FakeRequestContext(),
            new FakeCorrelationContext(),
            new FakeUnitOfWork(),
            Microsoft.Extensions.Options.Options.Create(new TaxVision.Auth.Application.Common.MfaOptions()),
            world.Domains,
            world.Platform,
            world.Access,
            CancellationToken.None
        );

    private static Task<BuildingBlocks.Results.Result<DiscoverLoginResponse>> Discover(
        World world,
        string email,
        string password,
        string? deviceToken = null,
        UserAccountKind? accountKind = null,
        SessionSurface surface = SessionSurface.Workspace
    ) =>
        DiscoverLoginHandler.Handle(
            new DiscoverLoginCommand(
                email,
                password,
                AccountKind: accountKind,
                DeviceToken: deviceToken,
                Surface: surface
            ),
            world.Users,
            world.Tenants,
            world.Hasher,
            world.Mfa,
            world.Sessions,
            world.Tickets,
            world.SecureTokens,
            world.Throttler,
            new FakeAuthAuditWriter(),
            new FakeRequestContext(),
            new FakeCorrelationContext(),
            new FakeUnitOfWork(),
            Microsoft.Extensions.Options.Options.Create(new TaxVision.Auth.Application.Common.MfaOptions()),
            world.Access,
            CancellationToken.None
        );

    private static Task<BuildingBlocks.Results.Result<HandoffTicketView>> Handoff(
        World world,
        Guid sessionRef,
        Guid chosenTenantId,
        string? mfaCode = null,
        bool rememberDevice = false
    ) =>
        IssueHandoffTicketHandler.Handle(
            new IssueHandoffTicketCommand(sessionRef, chosenTenantId, mfaCode, RememberDevice: rememberDevice),
            world.Sessions,
            world.Tickets,
            world.Tenants,
            world.Users,
            world.Mfa,
            world.Totp,
            world.Protector,
            world.SecureTokens,
            new FakeAuthAuditWriter(),
            new FakeRequestContext(),
            new FakeCorrelationContext(),
            new FakeUnitOfWork(),
            world.Access,
            CancellationToken.None
        );

    private static Task<BuildingBlocks.Results.Result<HandoffSessionResponse>> FromTicket(World world, Guid ticket) =>
        ExchangeHandoffTicketHandler.Handle(
            new ExchangeHandoffTicketCommand(ticket),
            world.Tickets,
            world.Users,
            world.Tenants,
            world.Roles,
            world.Issuer,
            new EmptyUserSessionRepository(),
            new NoopSessionTakeoverTicketStore(),
            new FakeSessionLifetimeGate(),
            world.Mfa,
            world.SecureTokens,
            new FakeAuthAuditWriter(),
            new FakeRequestContext(),
            new FakeCorrelationContext(),
            new FakeUnitOfWork(),
            world.Access,
            CancellationToken.None
        );

    /// <summary>Estado compartido de un escenario: oficinas (tenant + user) sembradas y los dobles.</summary>
    private sealed class World
    {
        public FakeUserRepository Users { get; } = new();
        public FakeTenantRegistry Tenants { get; } = new();
        public IPasswordHasher Hasher { get; init; } = new FakePasswordHasher(GoodPassword);
        public FakeMfaRepository Mfa { get; } = new();
        public FakeDiscoverySessionStore Sessions { get; } = new();
        public FakeHandoffTicketStore Tickets { get; } = new();
        public FakeLoginThrottler Throttler { get; } = new();
        public FakeSecureTokenService SecureTokens { get; } = new();
        public FakeTotpService Totp { get; } = new();
        public FakeSecretProtector Protector { get; } = new();
        public FakeRoleRepository Roles { get; } = new();
        public FakeAuthSessionIssuer Issuer { get; } = new();
        public FakeTenantDomainRepository Domains { get; } = new();
        public FixedPlatformSettings Platform { get; } = FixedPlatformSettings.For("taxoffix.test");
        public InMemoryPlanLimitsStore PlanLimits { get; } = new();
        public TaxVision.Auth.Application.Common.ApplicationAccessGate Access =>
            ApplicationAccessTestKit.Gate(PlanLimits, mfa: Mfa);

        public Tenant TenantOf(Guid tenantId) => Tenants.GetByIdAsync(tenantId).Result!;

        private readonly Dictionary<Guid, Guid> _userByTenant = [];

        public Guid AddOffice(
            string subdomain,
            UserActorType actorType,
            string email = "user@example.com",
            bool enrollTotp = false,
            string passwordHash = "hash"
        )
        {
            // El dominio solo admite al PlatformAdmin en la oficina reservada de plataforma.
            var isPlatform = actorType == UserActorType.PlatformAdmin;
            var tenantId = isPlatform ? PlatformTenant.Id : Guid.NewGuid();
            var tenant = Tenant
                .Register(
                    tenantId,
                    subdomain,
                    subdomain,
                    isPlatform ? TenantKind.Platform : TenantKind.Customer,
                    "America/Santo_Domingo"
                )
                .Value;
            var customerId = actorType == UserActorType.CustomerPortal ? Guid.NewGuid() : (Guid?)null;
            var user = User.Register(tenantId, "Test", "User", email, passwordHash, actorType, customerId).Value;
            Tenants.Add(tenant);
            Users.Add(email, user);
            _userByTenant[tenantId] = user.Id;
            if (enrollTotp)
            {
                var method = MfaMethod.Create(tenantId, user.Id, MfaMethodType.Totp, "cipher", null).Value;
                method.Confirm();
                Mfa.Enroll(user.Id, method);
                user.EnableMfa();
            }
            return tenantId;
        }

        public Guid UserIn(Guid tenantId) => _userByTenant[tenantId];
    }

    private sealed class FakePasswordHasher(string good) : IPasswordHasher
    {
        public bool NeedsRehash(string hash) => false;

        public string Hash(string password) => "hash";

        public bool Verify(string password, string hash) => password == good;
    }

    /// <summary>Cada oficina con su propia clave: el "hash" guardado es la clave en claro.</summary>
    private sealed class PerOfficePasswordHasher : IPasswordHasher
    {
        public bool NeedsRehash(string hash) => false;

        public string Hash(string password) => password;

        public bool Verify(string password, string hash) => password == hash;
    }

    private sealed class FakeLoginThrottler : ILoginThrottler
    {
        public TimeSpan? RetryAfter { get; set; }
        public int Failures { get; private set; }

        public Task<TimeSpan?> GetIpRetryAfterAsync(string? ipAddress, CancellationToken ct = default) =>
            Task.FromResult(RetryAfter);

        public Task RegisterFailureAsync(string? ipAddress, CancellationToken ct = default)
        {
            Failures++;
            return Task.CompletedTask;
        }

        // Mismo criterio que LoginThrottler: por email y tipo; sin tipo, los dos.
        public Dictionary<(string Email, UserAccountKind Kind), int> EmailFailures { get; } = [];
        public const int MaxEmailFailures = 10;

        private static UserAccountKind[] Kinds(UserAccountKind? kind) =>
            kind is { } only ? [only] : [UserAccountKind.Staff, UserAccountKind.Portal];

        public Task<TimeSpan?> GetEmailRetryAfterAsync(
            string email,
            UserAccountKind? accountKind,
            CancellationToken ct = default
        ) =>
            Task.FromResult<TimeSpan?>(
                Kinds(accountKind).Any(kind => EmailFailures.GetValueOrDefault((email, kind)) >= MaxEmailFailures)
                    ? TimeSpan.FromMinutes(5)
                    : null
            );

        public Task RegisterEmailFailureAsync(
            string email,
            UserAccountKind? accountKind,
            CancellationToken ct = default
        )
        {
            foreach (var kind in Kinds(accountKind))
                EmailFailures[(email, kind)] = EmailFailures.GetValueOrDefault((email, kind)) + 1;
            return Task.CompletedTask;
        }

        public Task ResetEmailFailuresAsync(string email, UserAccountKind? accountKind, CancellationToken ct = default)
        {
            foreach (var kind in Kinds(accountKind))
                EmailFailures.Remove((email, kind));
            return Task.CompletedTask;
        }

        public Task<bool> IsOtpResendThrottledAsync(Guid userId, CancellationToken ct = default) =>
            Task.FromResult(false);

        public Task RegisterOtpSentAsync(Guid userId, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<TimeSpan?> GetPasswordResetRetryAfterAsync(
            string email,
            string? ipAddress,
            CancellationToken ct = default
        ) => throw new NotSupportedException();

        public Task RegisterPasswordResetRequestAsync(
            string email,
            string? ipAddress,
            CancellationToken ct = default
        ) => throw new NotSupportedException();

        public Task<TimeSpan?> GetInvitationAcceptRetryAfterAsync(string? ipAddress, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task RegisterInvitationAcceptAttemptAsync(string? ipAddress, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<BuildingBlocks.Results.Result> AuthorizeOnboardingChallengeCreationAsync(
            string email,
            string ipAddress,
            CancellationToken ct = default
        ) => throw new NotSupportedException();

        public Task<BuildingBlocks.Results.Result> AuthorizeOnboardingResendAsync(
            Guid challengeId,
            CancellationToken ct = default
        ) => throw new NotSupportedException();
    }

    private sealed class FakeDiscoverySessionStore : IDiscoverySessionStore
    {
        private readonly Dictionary<Guid, DiscoverySession> _store = [];

        public Task<Guid> StoreAsync(DiscoverySession session, CancellationToken ct = default)
        {
            var reference = Guid.NewGuid();
            _store[reference] = session;
            return Task.FromResult(reference);
        }

        public Task<DiscoverySession?> PeekAsync(Guid reference, CancellationToken ct = default) =>
            Task.FromResult(_store.GetValueOrDefault(reference));

        public Task ConsumeAsync(Guid reference, CancellationToken ct = default)
        {
            _store.Remove(reference);
            return Task.CompletedTask;
        }

        public bool Contains(Guid reference) => _store.ContainsKey(reference);
    }

    private sealed class FakeHandoffTicketStore : IHandoffTicketStore
    {
        private readonly Dictionary<Guid, HandoffTicketPayload> _store = [];

        public HandoffTicketPayload? LastPayload { get; private set; }

        public Task<Guid> IssueAsync(HandoffTicketPayload payload, CancellationToken ct = default)
        {
            var ticket = Guid.NewGuid();
            _store[ticket] = payload;
            LastPayload = payload;
            return Task.FromResult(ticket);
        }

        public Task<HandoffTicketPayload?> ConsumeAsync(Guid ticket, CancellationToken ct = default)
        {
            if (_store.Remove(ticket, out var payload))
                return Task.FromResult<HandoffTicketPayload?>(payload);
            return Task.FromResult<HandoffTicketPayload?>(null);
        }
    }

    private sealed class FakeSecureTokenService : ISecureTokenService
    {
        public string GenerateToken(int byteLength = 32) => "token";

        public string GenerateNumericCode(int digits = 6) => "123456";

        public string Hash(string rawToken) => rawToken;
    }

    private sealed class FakeTotpService : ITotpService
    {
        public long? MatchStep(string base32Secret, string code, DateTime utcNow) =>
            ValidateCode(base32Secret, code, utcNow) ? (long)(utcNow - DateTime.UnixEpoch).TotalSeconds / 30 : null;

        public string GenerateSecret() => "secret";

        public string BuildOtpAuthUri(string accountName, string base32Secret, string issuer) => "uri";

        public bool ValidateCode(string base32Secret, string code, DateTime utcNow) => code == "valid-totp";
    }

    private sealed class FakeSecretProtector : ISecretProtector
    {
        public string Protect(string plaintext) => plaintext;

        public bool TryUnprotect(string? protectedValue, out string plaintext, out SecretUnprotectFailure failure)
        {
            plaintext = protectedValue ?? string.Empty;
            failure = SecretUnprotectFailure.None;
            return protectedValue is not null;
        }
    }

    private sealed class FakeAuthSessionIssuer : IAuthSessionIssuer
    {
        public List<(Guid UserId, SessionSurface Surface)> Started { get; } = [];

        public Task<IssuedTokens> StartSessionAsync(
            User user,
            string effectiveTimeZoneId,
            IReadOnlyCollection<string> roles,
            IReadOnlyCollection<string> authMethods,
            string? deviceName,
            SessionSurface surface,
            CancellationToken ct = default
        )
        {
            Started.Add((user.Id, surface));
            return Task.FromResult(new IssuedTokens("access", "refresh", 900, Guid.NewGuid()));
        }

        public Task<IssuedTokens> JoinSessionAsync(
            UserSession session,
            User user,
            string effectiveTimeZoneId,
            IReadOnlyCollection<string> roles,
            IReadOnlyCollection<string> authMethods,
            SessionSurface surface,
            CancellationToken ct = default
        ) => throw new NotSupportedException();

        public Task<IssuedTokens> RotateAsync(
            RefreshToken currentToken,
            UserSession session,
            User user,
            string effectiveTimeZoneId,
            IReadOnlyCollection<string> roles,
            IReadOnlyCollection<string> authMethods,
            CancellationToken ct = default
        ) => throw new NotSupportedException();
    }

    private sealed class FakeUserRepository : IUserRepository
    {
        public Task<IReadOnlyList<User>> GetActiveStaffForSlotGatingAsync(
            Guid tenantId,
            CancellationToken ct = default
        ) => Task.FromResult<IReadOnlyList<User>>([]);

        public Task<IReadOnlyList<User>> GetActiveByRoleAsync(
            Guid tenantId,
            Guid roleId,
            CancellationToken ct = default
        ) => Task.FromResult<IReadOnlyList<User>>([]);

        public Task<PagedResult<TenantOwnerReconciliationResponse>> ListTenantOwnersForReconciliationAsync(
            int page,
            int size,
            CancellationToken ct = default
        ) => Task.FromResult(new PagedResult<TenantOwnerReconciliationResponse>([], page, size, 0));

        public Task<PagedResult<CustomerPortalAccountReconciliationResponse>> ListPortalAccountsForReconciliationAsync(
            int page,
            int size,
            CancellationToken ct = default
        ) => Task.FromResult(new PagedResult<CustomerPortalAccountReconciliationResponse>([], page, size, 0));

        public Task<PagedResult<StaffUserReconciliationResponse>> ListStaffUsersForReconciliationAsync(
            int page,
            int size,
            CancellationToken ct = default
        ) => Task.FromResult(new PagedResult<StaffUserReconciliationResponse>([], page, size, 0));

        public Task<PagedResult<UserDirectoryReconciliationResponse>> ListUsersForDirectoryReconciliationAsync(
            int page,
            int size,
            CancellationToken ct = default
        ) => Task.FromResult(new PagedResult<UserDirectoryReconciliationResponse>([], page, size, 0));

        public Task<int> CountActiveAdminsAsync(Guid tenantId, CancellationToken ct = default) =>
            throw new NotSupportedException();

        // email → (tenantId → user)
        private readonly Dictionary<string, Dictionary<Guid, User>> _byEmail = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<Guid, User> _byId = [];

        public void Add(string email, User user)
        {
            if (!_byEmail.TryGetValue(email, out var offices))
                _byEmail[email] = offices = [];
            offices[user.TenantId] = user;
            _byId[user.Id] = user;
        }

        public User Get(Guid tenantId) => _byId.Values.First(u => u.TenantId == tenantId);

        public Task<IReadOnlyList<Guid>> GetActiveTenantIdsByEmailAsync(
            string email,
            UserAccountKind kind,
            CancellationToken ct = default
        ) =>
            Task.FromResult<IReadOnlyList<Guid>>(
                _byEmail.TryGetValue(email, out var offices)
                    ? offices.Where(office => office.Value.AccountKind == kind).Select(office => office.Key).ToList()
                    : []
            );

        public Task<User?> GetByEmailAsync(
            Guid tenantId,
            string email,
            UserAccountKind kind,
            CancellationToken ct = default
        ) =>
            Task.FromResult(
                _byEmail.TryGetValue(email, out var offices)
                && offices.GetValueOrDefault(tenantId) is { } user
                && user.AccountKind == kind
                    ? user
                    : null
            );

        public Task<User?> GetByIdAsync(Guid id, CancellationToken ct = default) =>
            Task.FromResult(_byId.GetValueOrDefault(id));

        public Task<bool> EmailExistsAsync(
            Guid tenantId,
            string email,
            UserAccountKind kind,
            CancellationToken ct = default
        ) => throw new NotSupportedException();

        public Task<User?> GetPortalUserByCustomerAsync(
            Guid tenantId,
            Guid customerId,
            CancellationToken ct = default
        ) => throw new NotSupportedException();

        public Task<User?> GetByOnboardingIdAsync(Guid onboardingId, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task AddAsync(User user, CancellationToken ct = default) => throw new NotSupportedException();

        public Task<int> CountActiveAsync(Guid tenantId, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<User?> GetPrimaryAdminAsync(Guid tenantId, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<(IReadOnlyList<User> Items, int TotalCount)> GetPagedAsync(
            Guid tenantId,
            int page,
            int size,
            string? search,
            bool? isActive,
            Guid? customerId = null,
            UserAccountKind? accountKind = null,
            CancellationToken ct = default
        ) => throw new NotSupportedException();
    }

    private sealed class FakeTenantRegistry : ITenantRegistry
    {
        private readonly Dictionary<Guid, Tenant> _tenants = [];

        public void Add(Tenant tenant) => _tenants[tenant.Id] = tenant;

        public Task<Tenant?> GetByIdAsync(Guid tenantId, CancellationToken ct = default) =>
            Task.FromResult(_tenants.GetValueOrDefault(tenantId));

        public Task UpsertCreatedAsync(
            Guid tenantId,
            string name,
            string subDomain,
            TenantKind kind,
            string defaultTimeZoneId,
            CancellationToken ct = default
        ) => throw new NotSupportedException();

        public Task SetActiveAsync(Guid tenantId, bool isActive, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task SetBillingBlockedAsync(
            Guid tenantId,
            bool blocked,
            string? reason,
            CancellationToken ct = default
        ) => throw new NotSupportedException();
    }

    private sealed class FakeMfaRepository : IMfaRepository
    {
        private readonly Dictionary<Guid, List<MfaMethod>> _methods = [];

        public void Enroll(Guid userId, MfaMethod method)
        {
            if (!_methods.TryGetValue(userId, out var list))
                _methods[userId] = list = [];
            list.Add(method);
        }

        public TenantMfaPolicy? Policy { get; set; }

        public Task<TenantMfaPolicy?> GetPolicyAsync(Guid tenantId, CancellationToken ct = default) =>
            Task.FromResult(Policy);

        public Task<IReadOnlyList<MfaMethod>> GetMethodsAsync(Guid userId, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<MfaMethod>>(_methods.TryGetValue(userId, out var list) ? list : []);

        public Task<IReadOnlyList<RecoveryCode>> GetRecoveryCodesAsync(Guid userId, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<RecoveryCode>>([]);

        public Task<MfaMethod?> GetMethodAsync(Guid userId, MfaMethodType type, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<MfaMethod?> GetMethodByIdAsync(Guid methodId, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task AddMethodAsync(MfaMethod method, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public void RemoveMethod(MfaMethod method) => throw new NotSupportedException();

        public Task AddChallengeAsync(MfaChallenge challenge, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<MfaChallenge?> GetChallengeByTicketHashAsync(string ticketHash, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task AddRecoveryCodesAsync(IEnumerable<RecoveryCode> codes, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public void RemoveRecoveryCodes(IEnumerable<RecoveryCode> codes) => throw new NotSupportedException();

        /// <summary>Dispositivos de confianza en memoria, indexados por hash como en la base.</summary>
        private readonly Dictionary<string, TrustedDevice> _devices = [];

        /// <summary>Los que se crearon durante el escenario, para poder afirmar sobre ellos.</summary>
        public IReadOnlyCollection<TrustedDevice> AddedDevices => _devices.Values;

        public Task<TrustedDevice?> GetTrustedDeviceByHashAsync(
            string deviceTokenHash,
            CancellationToken ct = default
        ) => Task.FromResult(_devices.TryGetValue(deviceTokenHash, out var device) ? device : null);

        public Task<IReadOnlyList<TrustedDevice>> GetTrustedDevicesAsync(Guid userId, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<TrustedDevice>>(_devices.Values.Where(d => d.UserId == userId).ToList());

        public Task AddTrustedDeviceAsync(TrustedDevice device, CancellationToken ct = default)
        {
            _devices[device.DeviceTokenHash] = device;
            return Task.CompletedTask;
        }

        public Task AddPolicyAsync(TenantMfaPolicy policy, CancellationToken ct = default) =>
            throw new NotSupportedException();
    }

    private sealed class FakeRoleRepository : IRoleRepository
    {
        public Task<IReadOnlyList<UserPermissionDeny>> GetActiveDeniesAsync(
            Guid userId,
            CancellationToken ct = default
        ) => Task.FromResult<IReadOnlyList<UserPermissionDeny>>([]);

        public Task<IReadOnlyList<(Guid UserId, Guid TenantId)>> GetUsersWithExpiredDeniesAsync(
            DateTime nowUtc,
            int take,
            CancellationToken ct = default
        ) => Task.FromResult<IReadOnlyList<(Guid UserId, Guid TenantId)>>([]);

        public Task<int> RemoveExpiredDeniesAsync(Guid userId, DateTime nowUtc, CancellationToken ct = default) =>
            Task.FromResult(0);

        public Task<IReadOnlyDictionary<Guid, IReadOnlyList<Role>>> GetRolesByUsersAsync(
            IReadOnlyCollection<Guid> userIds,
            CancellationToken ct = default
        ) =>
            Task.FromResult<IReadOnlyDictionary<Guid, IReadOnlyList<Role>>>(
                new Dictionary<Guid, IReadOnlyList<Role>>()
            );

        public Task<IReadOnlyDictionary<Guid, IReadOnlyList<Guid>>> GetDeniedPermissionIdsByUsersAsync(
            IReadOnlyCollection<Guid> userIds,
            CancellationToken ct = default
        ) =>
            Task.FromResult<IReadOnlyDictionary<Guid, IReadOnlyList<Guid>>>(
                new Dictionary<Guid, IReadOnlyList<Guid>>()
            );

        public Task<IReadOnlyList<Role>> GetUserRolesAsync(Guid userId, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<Role>>([]);

        public Task<IReadOnlyList<string>> GetEffectivePermissionCodesAsync(
            Guid userId,
            CancellationToken ct = default
        ) => Task.FromResult<IReadOnlyList<string>>([]);

        public Task<Role?> GetByIdAsync(Guid roleId, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<Role>> GetByTenantAsync(Guid tenantId, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<Role>> GetByIdsAsync(
            Guid tenantId,
            IReadOnlyCollection<Guid> roleIds,
            CancellationToken ct = default
        ) => throw new NotSupportedException();

        public Task AddAsync(Role role, CancellationToken ct = default) => throw new NotSupportedException();

        public Task<bool> NameExistsAsync(Guid tenantId, string name, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<int> CountUsersInRoleAsync(Guid roleId, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<Permission>> GetPermissionsCatalogAsync(CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task ReplaceUserRolesAsync(
            Guid userId,
            IReadOnlyCollection<Guid> roleIds,
            Guid? assignedByUserId,
            CancellationToken ct = default
        ) => throw new NotSupportedException();

        public Task EnsureSystemRolesAsync(Guid tenantId, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task EnsureSystemRolesCommittedAsync(Guid tenantId, CancellationToken ct = default) =>
            EnsureSystemRolesAsync(tenantId, ct);

        public Task<IReadOnlyList<Guid>> GetDeniedPermissionIdsAsync(Guid userId, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<Guid>>([]);

        public Task ReplaceUserDeniesAsync(
            Guid userId,
            IReadOnlyCollection<PermissionDenyInput> denies,
            Guid? deniedByUserId,
            CancellationToken ct = default
        ) => Task.CompletedTask;

        public Task<Role?> GetSystemRoleAsync(Guid tenantId, string systemRoleName, CancellationToken ct = default) =>
            throw new NotSupportedException();
    }
}
