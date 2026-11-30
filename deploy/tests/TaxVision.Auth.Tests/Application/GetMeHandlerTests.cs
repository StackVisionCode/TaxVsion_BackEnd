using BuildingBlocks.Tenancy;
using TaxVision.Auth.Application.Abstractions;
using TaxVision.Auth.Application.Users.Queries;
using TaxVision.Auth.Domain.Roles;
using TaxVision.Auth.Domain.Tenants;
using TaxVision.Auth.Domain.Users;

namespace TaxVision.Auth.Tests.Application;

/// <summary>
/// /auth/me trae la foto confirmada y si hay otra pasando el antivirus. Una pendiente de más de diez
/// minutos se reporta como no pendiente: para el front ya falló y vuelve a las iniciales.
/// </summary>
public sealed class GetMeHandlerTests
{
    [Fact]
    public async Task Sin_foto_no_hay_avatar_ni_pendiente()
    {
        var me = await HandleAsync(AvatarDoubles.Employee());

        Assert.Null(me.AvatarFileId);
        Assert.False(me.AvatarPending);
    }

    [Fact]
    public async Task Foto_confirmada_y_otra_pendiente_reciente()
    {
        var user = AvatarDoubles.Employee();
        var avatar = AvatarDoubles.GiveConfirmedAvatar(user);
        user.BeginAvatarChange(Guid.NewGuid(), DateTime.UtcNow);

        var me = await HandleAsync(user);

        Assert.Equal(avatar, me.AvatarFileId);
        Assert.True(me.AvatarPending);
    }

    [Fact]
    public async Task Pendiente_vencida_se_reporta_como_no_pendiente()
    {
        var user = AvatarDoubles.Employee();
        user.BeginAvatarChange(Guid.NewGuid(), DateTime.UtcNow - User.AvatarPendingTimeout - TimeSpan.FromMinutes(1));

        var me = await HandleAsync(user);

        Assert.False(me.AvatarPending);
        Assert.Null(me.AvatarFileId);
    }

    [Fact]
    public async Task Returns_the_language()
    {
        var user = AvatarDoubles.Employee();
        user.SetLanguage("es");

        var me = await HandleAsync(user);

        Assert.Equal("es", me.Language);
    }

    [Fact]
    public async Task Without_preference_the_language_is_null()
    {
        var me = await HandleAsync(AvatarDoubles.Employee());

        Assert.Null(me.Language);
    }

    [Fact]
    public async Task Says_whether_the_user_is_the_owner()
    {
        var owner = User.Register(
            Guid.NewGuid(),
            "Olga",
            "Owner",
            "olga@acme.com",
            "hash",
            UserActorType.TenantAdmin,
            onboardingId: Guid.NewGuid()
        ).Value;

        Assert.True((await HandleAsync(owner)).IsOwner);
        Assert.False((await HandleAsync(AvatarDoubles.Employee())).IsOwner);
    }

    // Inv. 05 A2: la aplicación de la sesión actual y su estado, para que la app avise de la gracia.
    [Fact]
    public async Task Says_the_application_of_the_current_session()
    {
        var client = User.Register(
            Guid.NewGuid(),
            "Cleo",
            "Client",
            "cleo@acme.com",
            "hash",
            UserActorType.CustomerPortal,
            Guid.NewGuid()
        ).Value;

        var app = await HandleAsync(client, TaxVision.Auth.Domain.RefreshTokens.SessionSurface.Mobile);
        var crm = await HandleAsync(AvatarDoubles.Employee());

        Assert.Equal("client_mobile", app.ApplicationAccess!.Application);
        Assert.Equal("Allowed", app.ApplicationAccess.State);
        Assert.Equal("crm_web", crm.ApplicationAccess!.Application);
    }

    private static async Task<MeResponse> HandleAsync(
        User user,
        TaxVision.Auth.Domain.RefreshTokens.SessionSurface surface =
            TaxVision.Auth.Domain.RefreshTokens.SessionSurface.Workspace
    )
    {
        var tenants = StubProxy<ITenantRegistry>.Create(
            (method, _) =>
                method.Name == nameof(ITenantRegistry.GetByIdAsync)
                    ? (
                        true,
                        Task.FromResult<Tenant?>(
                            Tenant.Register(user.TenantId, "Oficina", "oficina", TenantKind.Customer, "UTC").Value
                        )
                    )
                    : (false, null)
        );
        var roles = StubProxy<IRoleRepository>.Create(
            (method, _) =>
                method.Name switch
                {
                    nameof(IRoleRepository.GetUserRolesAsync) => (true, Task.FromResult<IReadOnlyList<Role>>([])),
                    nameof(IRoleRepository.GetEffectivePermissionCodesAsync) => (
                        true,
                        Task.FromResult<IReadOnlyList<string>>([])
                    ),
                    _ => (false, null),
                }
        );
        var planLimits = StubProxy<ITenantPlanLimitsStore>.Create(
            (method, _) =>
                method.Name == nameof(ITenantPlanLimitsStore.GetAsync)
                    ? (true, Task.FromResult<TenantPlanLimits?>(null))
                    : (false, null)
        );

        var result = await GetMeHandler.Handle(
            new GetMeQuery(user.Id, surface),
            AvatarDoubles.Users(user),
            tenants,
            roles,
            planLimits,
            StubProxy<IInvitationRepository>.Create((_, _) => (false, null)),
            ApplicationAccessTestKit.Gate(),
            CancellationToken.None
        );

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Code : null);
        return result.Value;
    }
}
