using BuildingBlocks.Tenancy;
using TaxVision.Auth.Application.Abstractions;
using TaxVision.Auth.Application.Common;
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

    // V2-F5-L12: la pantalla de oficina cerrada del CRM lee de aquí el cierre y el fin de la ventana.
    [Fact]
    public async Task Closed_office_reports_its_export_window()
    {
        var endsAt = DateTime.UtcNow.AddDays(30);

        var me = await HandleAsync(
            AvatarDoubles.Employee(),
            tenantShape: tenant =>
            {
                tenant.SetActive(false);
                tenant.SetExportWindow(endsAt);
            }
        );

        Assert.NotNull(me.ExportAccess);
        Assert.Equal(endsAt, me.ExportAccess!.WindowEndsAtUtc);
        Assert.Equal(endsAt.AddDays(-ClosedTenantExportWindow.Days), me.ExportAccess.ClosedAtUtc);
    }

    // CP-09 (D-91): la pantalla "office closed" del portal lee de aquí la fecha de corte.
    [Fact]
    public async Task Closed_office_reports_the_portal_download_window_to_its_client()
    {
        var endsAt = DateTime.UtcNow.AddDays(20);
        var client = TaxVision
            .Auth.Domain.Users.User.Register(
                Guid.NewGuid(),
                "Cleo",
                "Client",
                "cleo@example.com",
                "hash",
                TaxVision.Auth.Domain.Users.UserActorType.CustomerPortal,
                Guid.NewGuid()
            )
            .Value;

        var me = await HandleAsync(
            client,
            tenantShape: tenant =>
            {
                tenant.SetActive(false);
                tenant.SetPortalDownloadWindow(endsAt);
            }
        );
        var staff = await HandleAsync(
            AvatarDoubles.Employee(),
            tenantShape: tenant =>
            {
                tenant.SetActive(false);
                tenant.SetPortalDownloadWindow(endsAt);
            }
        );

        Assert.Equal(endsAt, me.PortalDownloadAccess?.EndsAtUtc);
        Assert.Null(staff.PortalDownloadAccess);
    }

    [Fact]
    public async Task Active_office_has_no_export_window()
    {
        Assert.Null((await HandleAsync(AvatarDoubles.Employee())).ExportAccess);
        Assert.Null(
            (
                await HandleAsync(
                    AvatarDoubles.Employee(),
                    tenantShape: tenant =>
                    {
                        tenant.SetActive(false);
                        tenant.SetExportWindow(DateTime.UtcNow.AddDays(-1));
                    }
                )
            ).ExportAccess
        );
    }

    [Fact]
    public async Task Says_whether_the_account_is_break_glass_and_when_it_ends()
    {
        var now = DateTime.UtcNow;
        var account = User.RegisterBreakGlass(
            "Rescue",
            "Account",
            "rescue@example.com",
            "hash",
            now,
            TimeSpan.FromHours(2)
        ).Value;

        var me = await HandleAsync(account);
        var employee = await HandleAsync(AvatarDoubles.Employee());

        Assert.True(me.IsBreakGlass);
        Assert.Equal(account.BreakGlassExpiresAtUtc, me.BreakGlassExpiresAtUtc);
        Assert.False(employee.IsBreakGlass);
        Assert.Null(employee.BreakGlassExpiresAtUtc);
    }

    private static async Task<MeResponse> HandleAsync(
        User user,
        TaxVision.Auth.Domain.RefreshTokens.SessionSurface surface =
            TaxVision.Auth.Domain.RefreshTokens.SessionSurface.Workspace,
        Action<Tenant>? tenantShape = null
    )
    {
        var tenant = Tenant.Register(user.TenantId, "Oficina", "oficina", TenantKind.Customer, "UTC").Value;
        tenantShape?.Invoke(tenant);
        var tenants = StubProxy<ITenantRegistry>.Create(
            (method, _) =>
                method.Name == nameof(ITenantRegistry.GetByIdAsync)
                    ? (true, Task.FromResult<Tenant?>(tenant))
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
            new InMemoryEmergencyAccessGrantRepository(),
            planLimits,
            StubProxy<IInvitationRepository>.Create((_, _) => (false, null)),
            ApplicationAccessTestKit.Gate(),
            CancellationToken.None
        );

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Code : null);
        return result.Value;
    }
}
