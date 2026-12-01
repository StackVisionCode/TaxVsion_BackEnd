using BuildingBlocks.Messaging.AuthIntegrationEvents;
using BuildingBlocks.Messaging.SubscriptionIntegrationEvents;
using BuildingBlocks.Results;
using Microsoft.Extensions.Options;
using TaxVision.Auth.Application.ApplicationAccess.Policy;
using TaxVision.Auth.Application.ApplicationAccess.PortalAccounts;
using TaxVision.Auth.Application.Customers.Commands;
using TaxVision.Auth.Application.Invitations.Commands;
using TaxVision.Auth.Domain.ApplicationAccess;
using TaxVision.Auth.Domain.Audit;
using TaxVision.Auth.Domain.Tenants;
using TaxVision.Auth.Domain.Users;

namespace TaxVision.Auth.Tests.Application;

/// <summary>
/// Inv. 08 F4/F5: cupo de clientes con acceso al portal o la app. Cuentan las cuentas de portal activas y las
/// invitaciones de portal pendientes (D1); se revisa al invitar por las dos entradas (D8), al aceptar y al reactivar.
/// Modo por base, Enforce por defecto (D2). Error <c>Plan.PortalClientLimitReached</c> con <c>{ limit }</c>.
/// </summary>
public sealed class PortalAccountLimitTests
{
    [Theory]
    [InlineData(9, 0, true)]
    [InlineData(8, 2, false)]
    [InlineData(10, 0, false)]
    [InlineData(0, 10, false)]
    public async Task Active_accounts_and_pending_invitations_take_a_place(int active, int pending, bool allowed)
    {
        var (tenantId, limits) = Limited(10);
        var guard = PortalAccountsTestKit.Guard(limits, new FixedPortalAccountCounts(active, pending));

        var error = await guard.CheckGrantAsync(tenantId, null, "portal_invitation", CancellationToken.None);

        Assert.Equal(allowed, error is null);
        if (!allowed)
        {
            Assert.Equal(PortalAccountLimitErrors.LimitReachedCode, error!.Code);
            Assert.Equal(10, error.Params!["limit"]);
        }
    }

    [Fact]
    public async Task Accepting_counts_its_own_invitation_once()
    {
        var (tenantId, limits) = Limited(10);

        var atTheLimit = PortalAccountsTestKit.Guard(limits, new FixedPortalAccountCounts(9, 1));
        var overTheLimit = PortalAccountsTestKit.Guard(limits, new FixedPortalAccountCounts(10, 1));

        Assert.Null(await atTheLimit.CheckAcceptAsync(tenantId, null, CancellationToken.None));
        Assert.NotNull(await overTheLimit.CheckAcceptAsync(tenantId, null, CancellationToken.None));
    }

    [Fact]
    public async Task Measure_lets_it_through_and_records_what_it_would_have_denied()
    {
        var (tenantId, limits) = Limited(1);
        var audit = new FakeAuthAuditWriter();
        var guard = PortalAccountsTestKit.Guard(
            limits,
            new FixedPortalAccountCounts(1, 0),
            ApplicationAccessMode.Measure,
            audit
        );

        var error = await guard.CheckGrantAsync(tenantId, null, "portal_invitation", CancellationToken.None);

        Assert.Null(error);
        Assert.Contains(audit.Logs, entry => entry.Action == AuthAuditAction.PortalClientLimitWouldDeny);
    }

    [Theory]
    [InlineData(ApplicationAccessMode.Off, true)]
    [InlineData(ApplicationAccessMode.Enforce, false)]
    public async Task Off_does_not_look_at_the_limit(ApplicationAccessMode mode, bool allowed)
    {
        var (tenantId, limits) = Limited(1);
        var guard = PortalAccountsTestKit.Guard(limits, new FixedPortalAccountCounts(5, 0), mode);

        Assert.Equal(allowed, await guard.CheckGrantAsync(tenantId, null, "x", CancellationToken.None) is null);
    }

    // Fallo abierto: sin la foto de la oficina o con cupo ilimitado, no topa.
    [Fact]
    public async Task Without_a_projected_limit_nothing_is_blocked()
    {
        var guard = PortalAccountsTestKit.Guard(counts: new FixedPortalAccountCounts(5_000, 0));

        Assert.Null(await guard.CheckGrantAsync(Guid.NewGuid(), null, "x", CancellationToken.None));
    }

    [Fact]
    public async Task The_usage_reports_active_accounts_as_used_and_pending_invitations_as_reserved()
    {
        var guard = PortalAccountsTestKit.Guard(counts: new FixedPortalAccountCounts(4, 2));
        var tenantId = Guid.NewGuid();

        var usage = await guard.UsageAsync(tenantId, "c", CancellationToken.None);

        Assert.Equal(
            ("clients.max_portal_accounts", "ongoing", 4L, 2L, tenantId),
            (usage.Key, usage.PeriodKey, usage.Used, usage.Reserved, usage.TenantId)
        );
    }

    // Entrada principal (CRM → Customer → Auth): al tope no se crea la invitación; reenviar una pendiente sí se puede.
    [Fact]
    public async Task The_customer_portal_invitation_stops_at_the_limit_but_a_resend_does_not()
    {
        var world = new AccountSessionFixture();
        var (limits, counts) = (new InMemoryPlanLimitsStore(), new FixedPortalAccountCounts());
        limits.Set(world.Tenant.Id, clientPortal: true).ApplyPortalAccountLimit(1);
        var invitations = new InMemoryInvitationRepository();
        var bus = new FakeMessageBus();
        var customer = Guid.NewGuid();

        var first = await IssueAsync(world, invitations, bus, limits, counts, customer);
        counts.Pending = 1;
        var resend = await IssueAsync(world, invitations, bus, limits, counts, customer);
        var another = await IssueAsync(world, invitations, bus, limits, counts, Guid.NewGuid(), "other@example.com");

        Assert.Equal(PortalInvitationOutcome.Invited, first.Value.Outcome);
        Assert.Equal(PortalInvitationOutcome.Resent, resend.Value.Outcome);
        Assert.Equal(PortalAccountLimitErrors.LimitReachedCode, another.Error.Code);
        Assert.Single(invitations.Invitations);
        Assert.Single(bus.Published.OfType<TenantUsageSummaryChangedIntegrationEvent>());
    }

    // D8: la segunda entrada (invitación de portal desde Users) pasa APP-018 y el cupo.
    [Theory]
    [InlineData(false, 0, "Auth.ClientApplicationsNotIncluded")]
    [InlineData(true, 1, PortalAccountLimitErrors.LimitReachedCode)]
    [InlineData(true, 0, null)]
    public async Task The_second_portal_invitation_entry_follows_the_same_rules(
        bool hasPortal,
        int active,
        string? expectedError
    )
    {
        var world = new AccountSessionFixture();
        var limits = new InMemoryPlanLimitsStore();
        limits.Set(world.Tenant.Id, clientPortal: hasPortal, clientMobile: false).ApplyPortalAccountLimit(1);
        var invitations = new InMemoryInvitationRepository();

        var result = await CreateInvitationHandler.Handle(
            new CreateInvitationCommand(
                world.Admin.Id,
                world.Tenant.Id,
                "client@example.com",
                UserActorType.CustomerPortal,
                Guid.NewGuid()
            ),
            world.Users,
            world.Tenants,
            invitations,
            new SequentialInvitationTokenService(),
            new NullAccountTokenProtector(),
            world.Roles,
            limits,
            world.Audit,
            world.Request,
            world.Correlation,
            Options.Create(new InvitationOptions()),
            world.UnitOfWork,
            new FakeMessageBus(),
            ApplicationAccessTestKit.Gate(limits),
            PortalAccountsTestKit.Guard(limits, new FixedPortalAccountCounts(active, 0)),
            CancellationToken.None
        );

        Assert.Equal(expectedError, result.IsFailure ? result.Error.Code : null);
        Assert.Equal(expectedError is null ? 1 : 0, invitations.Invitations.Count);
    }

    // Reactivar una cuenta de portal vuelve a ocupar plaza: con el cupo lleno no se reactiva (así no se esquiva).
    [Theory]
    [InlineData(1, PortalAccountLimitErrors.LimitReachedCode, false)]
    [InlineData(0, null, true)]
    public async Task Reactivating_a_portal_account_takes_a_place_again(
        int active,
        string? expectedError,
        bool reactivated
    )
    {
        var world = new AccountSessionFixture();
        var limits = new InMemoryPlanLimitsStore();
        limits.Set(world.Tenant.Id, clientPortal: true).ApplyPortalAccountLimit(1);
        var client = User.Register(
            world.Tenant.Id,
            "Ana",
            "Gomez",
            "ana@example.com",
            "hash",
            UserActorType.CustomerPortal,
            customerId: Guid.NewGuid()
        ).Value;
        client.Deactivate(world.Admin.Id, DateTime.UtcNow);
        world.Users.Add(client);

        var result = await TaxVision.Auth.Application.Users.Commands.ReactivateUserHandler.Handle(
            new TaxVision.Auth.Application.Users.Commands.ReactivateUserCommand(
                world.Tenant.Id,
                client.Id,
                world.Admin.Id
            ),
            world.Users,
            new InMemoryInvitationRepository(),
            limits,
            world.Audit,
            world.Request,
            world.Correlation,
            world.UnitOfWork,
            new FakeMessageBus(),
            PortalAccountsTestKit.Guard(limits, new FixedPortalAccountCounts(active, 0)),
            CancellationToken.None
        );

        Assert.Equal(expectedError, result.IsFailure ? result.Error.Code : null);
        Assert.Equal(reactivated, client.IsActive);
    }

    // D2: el PlatformAdmin cambia el modo con motivo; queda en el historial y se avisa a Subscription.
    [Fact]
    public async Task The_platform_admin_changes_the_mode_and_subscription_is_told()
    {
        var policies = new InMemoryApplicationAccessPolicies();
        var bus = new FakeMessageBus();

        var result = await ChangePortalAccountLimitPolicyHandler.Handle(
            new ChangePortalAccountLimitPolicyCommand("Pilot office", Guid.NewGuid(), ApplicationAccessMode.Measure),
            policies,
            new FakeUnitOfWork(),
            bus,
            CancellationToken.None
        );

        Assert.Equal(("Measure", "Enforce"), (result.Value.PortalAccountLimitMode, result.Value.Mode));
        var change = Assert.Single(Assert.Single(policies.Policies).Changes);
        Assert.Equal(("PortalAccountLimitMode", "Enforce", "Measure"), (change.Setting, change.Before, change.After));
        var notice = Assert.Single(bus.Published.OfType<QuotaEnforcementModeChangedIntegrationEvent>());
        Assert.Equal(
            ("clients.max_portal_accounts", "Auth", "Measure"),
            (notice.Key, notice.OwnerContext, notice.Mode)
        );
    }

    [Fact]
    public async Task At_startup_auth_announces_enforce_for_clients_and_seats()
    {
        var modes = await new AuthQuotaModeSource(new InMemoryApplicationAccessPolicies()).CurrentAsync(
            CancellationToken.None
        );

        Assert.Equal(
            ["clients.max_portal_accounts:Enforce", "seats.max:Enforce"],
            modes.Select(mode => $"{mode.Key}:{mode.Mode}")
        );
    }

    private static (Guid TenantId, InMemoryPlanLimitsStore Limits) Limited(int limit)
    {
        var tenantId = Guid.NewGuid();
        var limits = new InMemoryPlanLimitsStore();
        limits.Set(tenantId, clientPortal: true).ApplyPortalAccountLimit(limit);
        return (tenantId, limits);
    }

    private static Task<Result<PortalInvitationResult>> IssueAsync(
        AccountSessionFixture world,
        InMemoryInvitationRepository invitations,
        FakeMessageBus bus,
        InMemoryPlanLimitsStore limits,
        FixedPortalAccountCounts counts,
        Guid customerId,
        string email = "ana@example.com"
    ) =>
        IssueCustomerPortalInvitationHandler.Handle(
            new IssueCustomerPortalInvitationCommand(world.Tenant.Id, customerId, email, world.Admin.Id),
            world.Users,
            world.Tenants,
            invitations,
            new SequentialInvitationTokenService(),
            new NullAccountTokenProtector(),
            world.Audit,
            world.Request,
            world.Correlation,
            Options.Create(new InvitationOptions()),
            world.UnitOfWork,
            bus,
            ApplicationAccessTestKit.Gate(limits),
            PortalAccountsTestKit.Guard(limits, counts),
            CancellationToken.None
        );
}
