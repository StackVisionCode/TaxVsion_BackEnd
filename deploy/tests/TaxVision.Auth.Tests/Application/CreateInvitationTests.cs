using System.Reflection;
using BuildingBlocks.ActorTypeAuthorization;
using BuildingBlocks.Tenancy;
using BuildingBlocks.Web.ActorTypeAuthorization;
using Microsoft.Extensions.Options;
using TaxVision.Auth.Api.Controllers;
using TaxVision.Auth.Application.Abstractions;
using TaxVision.Auth.Application.Invitations;
using TaxVision.Auth.Application.Invitations.Commands;
using TaxVision.Auth.Domain.Roles;
using TaxVision.Auth.Domain.Users;

namespace TaxVision.Auth.Tests.Application;

/// <summary>DV2-12: invitar a un operador con un rol de plataforma pasa el techo de permisos.</summary>
public sealed class CreateInvitationTests
{
    [Fact]
    public async Task Operator_invitation_with_platform_role_passes_the_ceiling()
    {
        var world = new AccountSessionFixture(UserActorType.PlatformAdmin);
        var platformPermission = Permission.Seed(
            Guid.NewGuid(),
            "platform.config.read",
            "platform",
            "desc",
            isCustomerPortal: false,
            isAssignableByTenant: false,
            platformOnly: true
        );
        var role = Role.Create(PlatformTenant.Id, "Support", null, targetActorType: UserActorType.PlatformAdmin).Value;
        Assert.True(role.SetPermissions([platformPermission.Id]).IsSuccess);
        var roles = SeededRoles.With([role], [platformPermission]);
        var limits = new InMemoryPlanLimitsStore();
        var invitations = new InMemoryInvitationRepository();

        var result = await CreateInvitationHandler.Handle(
            new CreateInvitationCommand(
                world.Admin.Id,
                PlatformTenant.Id,
                "operator@example.com",
                UserActorType.PlatformAdmin,
                null,
                [role.Id]
            ),
            world.Users,
            world.Tenants,
            invitations,
            new SequentialInvitationTokenService(),
            new NullAccountTokenProtector(),
            roles,
            limits,
            world.Audit,
            world.Request,
            world.Correlation,
            Options.Create(new InvitationOptions()),
            world.UnitOfWork,
            new FakeMessageBus(),
            ApplicationAccessTestKit.Gate(limits),
            PortalAccountsTestKit.Guard(limits, new FixedPortalAccountCounts(0, 0)),
            CancellationToken.None
        );

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Message : null);
        Assert.Single(invitations.Invitations);
    }

    /// <summary>PC-02: un operador no invita al administrador de una oficina sin sello ni motivo.</summary>
    [Fact]
    public async Task An_operator_cannot_invite_an_office_administrator()
    {
        var world = new AccountSessionFixture(UserActorType.PlatformAdmin);
        var office = new AccountSessionFixture();
        var limits = new InMemoryPlanLimitsStore();
        var invitations = new InMemoryInvitationRepository();

        var result = await CreateInvitationHandler.Handle(
            new CreateInvitationCommand(
                world.Admin.Id,
                office.Tenant.Id,
                "admin@example.com",
                UserActorType.TenantAdmin,
                null
            ),
            world.Users,
            office.Tenants,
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
            PortalAccountsTestKit.Guard(limits, new FixedPortalAccountCounts(0, 0)),
            CancellationToken.None
        );

        Assert.True(result.IsFailure);
        Assert.Equal("Invitation.Forbidden", result.Error.Code);
        Assert.Empty(invitations.Invitations);
    }

    /// <summary>PC-02: la consola invita por auth/platform (sello y motivo); estas rutas son solo de la oficina.</summary>
    [Theory]
    [InlineData(nameof(InvitationsController.Create))]
    [InlineData(nameof(InvitationsController.Resend))]
    [InlineData(nameof(InvitationsController.Cancel))]
    public void The_office_invitation_routes_are_closed_to_operators(string action) =>
        Assert.DoesNotContain(
            ActorType.PlatformAdmin,
            typeof(InvitationsController).GetMethod(action)!.GetCustomAttribute<AllowActorTypesAttribute>()!.ActorTypes
        );

    /// <summary>Roles y catálogo sembrados; el resto del repositorio se comporta como <see cref="NoRolesRepository"/>.</summary>
    public class SeededRoles : DispatchProxy
    {
        private readonly NoRolesRepository _inner = new();
        private IReadOnlyList<Role> _roles = [];
        private IReadOnlyList<Permission> _catalog = [];

        public static IRoleRepository With(IReadOnlyList<Role> roles, IReadOnlyList<Permission> catalog)
        {
            var proxy = Create<IRoleRepository, SeededRoles>();
            var seeded = (SeededRoles)(object)proxy;
            seeded._roles = roles;
            seeded._catalog = catalog;
            return proxy;
        }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) =>
            targetMethod!.Name switch
            {
                nameof(IRoleRepository.GetByIdsAsync) => Task.FromResult(_roles),
                nameof(IRoleRepository.GetPermissionsCatalogAsync) => Task.FromResult(_catalog),
                _ => targetMethod.Invoke(_inner, args),
            };
    }
}
