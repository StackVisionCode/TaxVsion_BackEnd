using System.Reflection;
using BuildingBlocks.Authorization;
using BuildingBlocks.Messaging.AuthIntegrationEvents;
using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Results;
using BuildingBlocks.Tenancy;
using BuildingBlocks.Web.ActorTypeAuthorization;
using BuildingBlocks.Web.Security;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using TaxVision.Auth.Api.Controllers;
using TaxVision.Auth.Application.Abstractions;
using TaxVision.Auth.Application.Common;
using TaxVision.Auth.Application.Platform.Incidents;
using TaxVision.Auth.Domain.Platform;
using TaxVision.Auth.Domain.Sessions;
using TaxVision.Auth.Domain.Tenants;
using TaxVision.Auth.Domain.Users;
using TaxVision.Auth.Tests.Domain;
using Wolverine;

namespace TaxVision.Auth.Tests.Application;

/// <summary>
/// V2-F3-L03: con una concesión activa para esa oficina, el operador corta todas sus sesiones, un usuario por unidad,
/// y la oficina recibe el aviso. Sin concesión, o con la de otra oficina, nada se corta.
/// </summary>
public sealed class RevokeTenantSessionsTests
{
    private static readonly Guid Office = EmergencyAccessGrantTests.Office;
    private static readonly Guid OtherOffice = Guid.Parse("30000000-0000-0000-0000-0000000000d4");
    private const string Reason = "Contain the compromised office sessions now.";

    [Fact]
    public async Task Requires_active_grant_for_the_same_tenant()
    {
        var context = new Context();

        // Sin concesión.
        Assert.Equal(EmergencyGrantErrors.ScopeMismatch, (await context.RevokeAsync(Office, Guid.NewGuid())).Error);

        // Activa, pero para otra oficina.
        var other = context.ActiveGrant(OtherOffice);
        Assert.Equal(EmergencyGrantErrors.ScopeMismatch, (await context.RevokeAsync(Office, other.Id)).Error);

        // Pedida y sin aprobar.
        var pending = context.RequestedGrant(Office);
        Assert.Equal(EmergencyGrantErrors.ScopeMismatch, (await context.RevokeAsync(Office, pending.Id)).Error);

        // Activa para la oficina, pero el cuerpo nombra otra concesión.
        var active = context.ActiveGrant(Office);
        Assert.Equal(EmergencyGrantErrors.ScopeMismatch, (await context.RevokeAsync(Office, other.Id)).Error);

        // De otro operador: no es la del solicitante.
        Assert.Equal(
            EmergencyGrantErrors.ScopeMismatch,
            (await context.RevokeAsync(Office, active.Id, EmergencyAccessGrantTests.Approver)).Error
        );

        Assert.All(context.Sessions.Sessions, session => Assert.True(session.IsActive));
        Assert.Equal(0, context.Units.Runs);
        Assert.Empty(context.Bus.Published);
        Assert.Empty(context.UnitBus.Published);
    }

    [Fact]
    public async Task Rejects_platform_tenant()
    {
        var context = new Context();
        var grant = context.ActiveGrant(Office);

        var platform = await context.RevokeAsync(PlatformTenant.Id, grant.Id);
        var unknown = await context.RevokeAsync(Guid.NewGuid(), grant.Id);

        Assert.Equal(EmergencyGrantErrors.OfficeNotCustomer, platform.Error);
        Assert.Equal(EmergencyGrantErrors.OfficeNotFound, unknown.Error);
        Assert.Equal(0, context.Units.Runs);
        Assert.Empty(context.Bus.Published);
    }

    [Fact]
    public async Task Revokes_every_active_session_and_notifies_office()
    {
        var context = new Context();
        var grant = context.ActiveGrant(Office);

        var result = await context.RevokeAsync(Office, grant.Id);

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Message : null);
        Assert.Equal(3, result.Value.SessionsRevoked);
        Assert.Equal(2, result.Value.UsersAffected);
        Assert.Equal(0, result.Value.UsersFailed);

        // Todas las de la oficina cortadas con su motivo; la de otra oficina sigue viva.
        var office = context.Sessions.Sessions.Where(session => session.TenantId == Office).ToList();
        Assert.All(office, session => Assert.False(session.IsActive));
        Assert.All(office, session => Assert.Equal(TenantSessionContainment.CutoffReason, session.RevokedReason));
        Assert.True(context.Sessions.Sessions.Single(session => session.TenantId == OtherOffice).IsActive);
        Assert.Equal(office.Select(session => session.Id).Order(), context.Denylist.Denied.Order());

        // Una unidad por usuario, cada una con su propio aviso de sesión terminada.
        Assert.Equal(2, context.Units.Runs);
        Assert.Equal(Office, context.Units.TenantId);
        var ended = context.UnitBus.Published.OfType<SessionEndedIntegrationEvent>().ToList();
        Assert.Equal(new[] { context.Staff.Id, context.Client.Id }.Order(), ended.Select(evt => evt.UserId).Order());
        Assert.All(ended, evt => Assert.Equal(TenantSessionContainment.CutoffReason, evt.Reason));

        // Auditoría con el sello y el conteo.
        var audit = AuthOperatorStamps.SingleAudit(context.Bus.Published);
        Assert.Equal(TenantSessionContainment.AuditAction, audit.Action);
        Assert.Equal(Office, audit.TargetTenantId);
        Assert.Equal(EmergencyAccessGrantTests.Requester, audit.OperatorUserId);
        Assert.Equal(Reason, audit.Reason);
        Assert.Contains("\"sessionsRevoked\":3", audit.AfterJson);

        // Aviso a la oficina, con id fijo por concesión.
        var notice = Assert.Single(context.Bus.Published.OfType<OfficeSessionsRevokedIntegrationEvent>());
        Assert.Equal(Office, notice.TenantId);
        Assert.Equal(3, notice.RevokedSessionCount);
        Assert.Equal(TenantSessionContainment.NoticeEventIdFor(grant.Id), notice.EventId);
    }

    [Fact]
    public void Endpoint_requires_contain_permission_and_reauthentication()
    {
        var action = typeof(PlatformTenantSessionsController).GetMethod(
            nameof(PlatformTenantSessionsController.RevokeAll)
        )!;

        Assert.Equal(
            HasPermissionAttribute.PolicyPrefix + PlatformPermissions.SecurityIncidentContain,
            action.GetCustomAttribute<HasPermissionAttribute>()!.Policy
        );
        Assert.NotNull(action.GetCustomAttribute<RequireRecentAuthenticationAttribute>());
        Assert.Equal("revoke-all", action.GetCustomAttribute<HttpPostAttribute>()!.Template);
        Assert.Equal(
            "auth/platform/tenants/{tenantId:guid}/sessions",
            typeof(PlatformTenantSessionsController).GetCustomAttribute<RouteAttribute>()!.Template
        );
    }

    private sealed class Context
    {
        public Context()
        {
            Tenants.Add(
                Tenant.Register(Office, "Contained Office", "contained-office", TenantKind.Customer, "UTC").Value
            );
            Tenants.Add(Tenant.Register(OtherOffice, "Other Office", "other-office", TenantKind.Customer, "UTC").Value);
            Tenants.Add(Tenant.Register(PlatformTenant.Id, "Platform", "platform", TenantKind.Platform, "UTC").Value);

            Staff = Person(Office, "sam", UserActorType.TenantAdmin);
            Client = Person(Office, "cleo", UserActorType.CustomerPortal);
            var outsider = Person(OtherOffice, "otto", UserActorType.TenantEmployee);
            Session(Staff);
            Session(Staff);
            Session(Client);
            Session(outsider);

            var services = new ServiceCollection()
                .AddSingleton<IUserRepository>(Users)
                .AddSingleton(new SessionAccessCutoff(Sessions, Denylist, new RecordingSessionRevocationPublisher()))
                .BuildServiceProvider();
            Units = new InlineAuthUnitRunner(services, UnitBus);
        }

        public FakeMessageBus Bus { get; } = new();
        public FakeMessageBus UnitBus { get; } = new();
        public InMemoryUserRepository Users { get; } = new();
        public InMemoryTenantRegistry Tenants { get; } = new();
        public InMemorySessionRepository Sessions { get; } = new();
        public InMemoryEmergencyAccessGrantRepository Grants { get; } = new();
        public RecordingAccessTokenDenylist Denylist { get; } = new();
        public InlineAuthUnitRunner Units { get; }
        public User Staff { get; }
        public User Client { get; }

        public EmergencyAccessGrant RequestedGrant(Guid office)
        {
            var grant = EmergencyAccessGrant
                .Request(
                    EmergencyAccessGrantTests.Requester,
                    office,
                    TenantKind.Customer,
                    EmergencyAccessGrantTests.Incident,
                    EmergencyAccessCapability.IncidentContainment,
                    90,
                    Reason,
                    null,
                    DateTime.UtcNow
                )
                .Value;
            Grants.Grants.Add(grant);
            return grant;
        }

        public EmergencyAccessGrant ActiveGrant(Guid office)
        {
            var grant = RequestedGrant(office);
            Assert.True(grant.Approve(EmergencyAccessGrantTests.Approver, true, DateTime.UtcNow).IsSuccess);
            return grant;
        }

        public Task<Result<RevokeTenantSessionsResponse>> RevokeAsync(
            Guid tenantId,
            Guid grantId,
            Guid? operatorId = null
        )
        {
            var actor = operatorId ?? EmergencyAccessGrantTests.Requester;
            return RevokeTenantSessionsHandler.Handle(
                new RevokeTenantSessionsCommand(
                    actor,
                    tenantId,
                    grantId,
                    Reason,
                    new PlatformOperatorStamp(actor, "203.0.113.7", "trace-contain")
                ),
                Tenants,
                Grants,
                Sessions,
                Units,
                new AvatarCorrelation(),
                Bus,
                CancellationToken.None
            );
        }

        private User Person(Guid tenantId, string name, UserActorType actorType)
        {
            var customerId = actorType == UserActorType.CustomerPortal ? Guid.NewGuid() : (Guid?)null;
            var user = User.Register(
                tenantId,
                name,
                "Person",
                $"{name}@office.test",
                "hash",
                actorType,
                customerId
            ).Value;
            Users.Add(user);
            return user;
        }

        private void Session(User user) =>
            Sessions.Sessions.Add(
                UserSession.Start(user.TenantId, user.Id, "Chrome en Windows", "agent", "203.0.113.10")
            );
    }

    /// <summary>Corre cada unidad en línea con los mismos servicios y un bus propio de las unidades.</summary>
    internal sealed class InlineAuthUnitRunner(IServiceProvider services, FakeMessageBus bus) : IAuthUnitRunner
    {
        public int Runs { get; private set; }
        public Guid TenantId { get; private set; }

        public async Task<AuthUnitOutcome> RunAsync(
            Guid tenantId,
            Func<IServiceProvider, IMessageBus, CancellationToken, Task<bool>> work,
            CancellationToken ct
        )
        {
            TenantId = tenantId;
            Runs++;
            return await work(services, bus, ct) ? AuthUnitOutcome.Committed : AuthUnitOutcome.Skipped;
        }
    }
}
