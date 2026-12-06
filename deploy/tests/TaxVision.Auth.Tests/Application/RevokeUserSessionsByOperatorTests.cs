using System.Reflection;
using BuildingBlocks.Authorization;
using BuildingBlocks.Messaging.AuthIntegrationEvents;
using BuildingBlocks.Results;
using BuildingBlocks.Tenancy;
using BuildingBlocks.Web.ActorTypeAuthorization;
using BuildingBlocks.Web.Security;
using Microsoft.AspNetCore.Mvc;
using TaxVision.Auth.Api.Controllers;
using TaxVision.Auth.Application.Common;
using TaxVision.Auth.Application.Platform.Offices;
using TaxVision.Auth.Application.Platform.Security;
using TaxVision.Auth.Domain.Audit;
using TaxVision.Auth.Domain.Sessions;
using TaxVision.Auth.Domain.Tenants;
using TaxVision.Auth.Domain.Users;

namespace TaxVision.Auth.Tests.Application;

/// <summary>
/// V2-F5-L07: a pedido de la oficina, el operador corta las sesiones de un usuario suyo con motivo. Reutiliza
/// <see cref="SessionAccessCutoff"/>, avisa <c>SessionEnded</c> después de guardar, queda auditado y la oficina
/// recibe la alerta de seguridad.
/// </summary>
public sealed class RevokeUserSessionsByOperatorTests
{
    private static readonly Guid Office = Guid.Parse("30000000-0000-0000-0000-0000000007b1");
    private static readonly Guid OtherOffice = Guid.Parse("30000000-0000-0000-0000-0000000007b2");
    private const string Reason = "The office reported a lost laptop for this user.";

    [Fact]
    public async Task Requires_reason()
    {
        var context = new Context();

        var missing = await context.RevokeAsync(Office, context.Target.Id, null);
        var tooShort = await context.RevokeAsync(Office, context.Target.Id, "lost");

        Assert.True(missing.IsFailure);
        Assert.True(tooShort.IsFailure);
        Assert.All(context.Sessions.Sessions, session => Assert.True(session.IsActive));
        Assert.Empty(context.Bus.Published);
        Assert.Equal(0, context.UnitOfWork.SaveChangesCallCount);
    }

    [Fact]
    public async Task Revokes_sessions_audits_and_notifies_office()
    {
        var context = new Context();

        var result = await context.RevokeAsync(Office, context.Target.Id, Reason);

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Message : null);
        Assert.Equal(2, result.Value.SessionsRevoked);
        var target = context.Sessions.Sessions.Where(session => session.UserId == context.Target.Id).ToList();
        Assert.All(target, session => Assert.False(session.IsActive));
        Assert.All(
            target,
            session => Assert.Equal(RevokeUserSessionsByOperatorHandler.CutoffReason, session.RevokedReason)
        );
        Assert.True(context.Sessions.Sessions.Single(session => session.UserId == context.Colleague.Id).IsActive);
        Assert.Equal(target.Select(session => session.Id).Order(), context.Denylist.Denied.Order());

        // Guardar antes de publicar.
        Assert.Equal(1, context.UnitOfWork.SaveChangesCallCount);

        var ended = Assert.Single(context.Bus.Published.OfType<SessionEndedIntegrationEvent>());
        Assert.Equal(context.Target.Id, ended.UserId);
        Assert.Equal(RevokeUserSessionsByOperatorHandler.CutoffReason, ended.Reason);

        var audit = AuthOperatorStamps.SingleAudit(context.Bus.Published);
        Assert.Equal(RevokeUserSessionsByOperatorHandler.AuditAction, audit.Action);
        Assert.Equal(Office, audit.TargetTenantId);
        Assert.Equal(Reason, audit.Reason);
        Assert.Contains("\"sessionsRevoked\":2", audit.AfterJson);

        // La oficina recibe la alerta y lo ve en su auditoría, sin datos del operador.
        var alert = Assert.Single(context.Bus.Published.OfType<SecurityAlertIntegrationEvent>());
        Assert.Equal(SecurityAlertType.SessionsRevokedByPlatform, alert.AlertType);
        Assert.Equal(Office, alert.TenantId);
        Assert.Equal(context.Target.Id, alert.UserId);
        Assert.Null(alert.IpAddress);
        var log = Assert.Single(context.Audit.Logs);
        Assert.Equal(AuthAuditAction.AllSessionsRevoked, log.Action);
        Assert.Equal(Office, log.TenantId);
        Assert.Equal(context.Target.Id, log.TargetId);
        Assert.Null(log.UserId);
        Assert.Null(log.IpAddress);
    }

    [Fact]
    public async Task Rejects_platform_tenant_and_users_of_another_office()
    {
        var context = new Context();

        var platform = await context.RevokeAsync(PlatformTenant.Id, context.Target.Id, Reason);
        var unknown = await context.RevokeAsync(Guid.NewGuid(), context.Target.Id, Reason);
        var otherOffice = await context.RevokeAsync(OtherOffice, context.Target.Id, Reason);

        Assert.Equal(PlatformOfficeErrors.OfficeNotCustomer, platform.Error);
        Assert.Equal(PlatformOfficeErrors.OfficeNotFound, unknown.Error);
        Assert.Equal("User.NotFound", otherOffice.Error.Code);
        Assert.All(context.Sessions.Sessions, session => Assert.True(session.IsActive));
        Assert.Empty(context.Bus.Published);
    }

    [Fact]
    public void Endpoint_requires_revoke_permission_and_reauthentication()
    {
        var action = typeof(PlatformTenantSessionsController).GetMethod(
            nameof(PlatformTenantSessionsController.RevokeUser)
        )!;

        Assert.Equal(
            HasPermissionAttribute.PolicyPrefix + PlatformPermissions.SecuritySessionsRevoke,
            action.GetCustomAttribute<HasPermissionAttribute>()!.Policy
        );
        Assert.NotNull(action.GetCustomAttribute<RequireRecentAuthenticationAttribute>());
        Assert.Equal("users/{userId:guid}/revoke", action.GetCustomAttribute<HttpPostAttribute>()!.Template);
    }

    private sealed class Context
    {
        public Context()
        {
            Tenants.Add(Tenant.Register(Office, "Revoke Office", "revoke-office", TenantKind.Customer, "UTC").Value);
            Tenants.Add(Tenant.Register(OtherOffice, "Other Office", "other-office", TenantKind.Customer, "UTC").Value);
            Tenants.Add(Tenant.Register(PlatformTenant.Id, "Platform", "platform", TenantKind.Platform, "UTC").Value);

            Target = Person(Office, "tara", UserActorType.TenantEmployee);
            Colleague = Person(Office, "carl", UserActorType.TenantAdmin);
            Session(Target);
            Session(Target);
            Session(Colleague);
        }

        public FakeMessageBus Bus { get; } = new();
        public FakeUnitOfWork UnitOfWork { get; } = new();
        public FakeAuthAuditWriter Audit { get; } = new();
        public InMemoryUserRepository Users { get; } = new();
        public InMemoryTenantRegistry Tenants { get; } = new();
        public InMemorySessionRepository Sessions { get; } = new();
        public RecordingAccessTokenDenylist Denylist { get; } = new();
        public User Target { get; }
        public User Colleague { get; }

        public Task<Result<RevokeUserSessionsByOperatorResponse>> RevokeAsync(
            Guid tenantId,
            Guid userId,
            string? reason
        ) =>
            RevokeUserSessionsByOperatorHandler.Handle(
                new RevokeUserSessionsByOperatorCommand(
                    AuthOperatorStamps.OperatorId,
                    tenantId,
                    userId,
                    reason,
                    AuthOperatorStamps.Operator
                ),
                Tenants,
                Users,
                new SessionAccessCutoff(Sessions, Denylist, new RecordingSessionRevocationPublisher()),
                Audit,
                new AvatarCorrelation(),
                UnitOfWork,
                Bus,
                CancellationToken.None
            );

        private User Person(Guid tenantId, string name, UserActorType actorType)
        {
            var user = User.Register(tenantId, name, "Person", $"{name}@office.test", "hash", actorType).Value;
            Users.Add(user);
            return user;
        }

        private void Session(User user) =>
            Sessions.Sessions.Add(
                UserSession.Start(user.TenantId, user.Id, "Chrome en Windows", "agent", "203.0.113.10")
            );
    }
}
