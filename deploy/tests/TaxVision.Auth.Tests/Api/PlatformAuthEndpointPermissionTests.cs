using System.Reflection;
using BuildingBlocks.Authorization;
using BuildingBlocks.Web.ActorTypeAuthorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Routing;
using TaxVision.Auth.Api.Controllers;
using TaxVision.Auth.Domain.Roles;

namespace TaxVision.Auth.Tests.Api;

/// <summary>
/// Acciones de plataforma de Auth con su permiso propio: exactamente un permiso efectivo por acción
/// (el de la clase y el del método se exigen juntos).
/// </summary>
public sealed class PlatformAuthEndpointPermissionTests
{
    [Fact]
    public void Publish_terms_requires_terms_publish() =>
        AssertSinglePermission<TermsVersionsController>(
            nameof(TermsVersionsController.Publish),
            PlatformPermissions.TermsPublish
        );

    [Fact]
    public void Application_access_get_requires_config_read() =>
        AssertSinglePermission<ApplicationAccessPolicyAdminController>(
            nameof(ApplicationAccessPolicyAdminController.Get),
            PlatformPermissions.ConfigRead
        );

    [Fact]
    public void Application_access_history_requires_config_read() =>
        AssertSinglePermission<ApplicationAccessPolicyAdminController>(
            nameof(ApplicationAccessPolicyAdminController.History),
            PlatformPermissions.ConfigRead
        );

    [Fact]
    public void Application_access_put_requires_applications_access_manage() =>
        AssertSinglePermission<ApplicationAccessPolicyAdminController>(
            nameof(ApplicationAccessPolicyAdminController.Change),
            PlatformPermissions.ApplicationsAccessManage
        );

    [Fact]
    public void Portal_account_limit_requires_quota_policy_manage() =>
        AssertSinglePermission<ApplicationAccessPolicyAdminController>(
            nameof(ApplicationAccessPolicyAdminController.ChangePortalAccountLimit),
            PlatformPermissions.QuotaPolicyManage
        );

    [Fact]
    public void Session_policy_get_requires_config_read() =>
        AssertSinglePermission<SessionPolicyAdminController>(
            nameof(SessionPolicyAdminController.Get),
            PlatformPermissions.ConfigRead
        );

    [Fact]
    public void Session_policy_put_requires_session_policy_manage() =>
        AssertSinglePermission<SessionPolicyAdminController>(
            nameof(SessionPolicyAdminController.Update),
            PlatformPermissions.SecuritySessionPolicyManage
        );

    [Fact]
    public void Closed_office_portal_policy_get_requires_config_read() =>
        AssertSinglePermission<ClosedOfficePortalPolicyAdminController>(
            nameof(ClosedOfficePortalPolicyAdminController.Get),
            PlatformPermissions.ConfigRead
        );

    [Fact]
    public void Closed_office_portal_policy_put_requires_session_policy_manage() =>
        AssertSinglePermission<ClosedOfficePortalPolicyAdminController>(
            nameof(ClosedOfficePortalPolicyAdminController.Update),
            PlatformPermissions.SecuritySessionPolicyManage
        );

    [Fact]
    public void Platform_mfa_policy_get_requires_config_read() =>
        AssertSinglePermission<PlatformMfaPolicyController>(
            nameof(PlatformMfaPolicyController.Get),
            PlatformPermissions.ConfigRead
        );

    // V2-F4-L01: cambiar la política MFA de plataforma pide su permiso y una reautenticación reciente.
    [Fact]
    public void Platform_mfa_policy_put_requires_mfa_policy_manage_and_reauthentication()
    {
        AssertSinglePermission<PlatformMfaPolicyController>(
            nameof(PlatformMfaPolicyController.Update),
            PlatformPermissions.SecurityMfaPolicyManage
        );
        Assert.NotNull(
            typeof(PlatformMfaPolicyController)
                .GetMethod(nameof(PlatformMfaPolicyController.Update))!
                .GetCustomAttribute<BuildingBlocks.Web.Security.RequireRecentAuthenticationAttribute>()
        );
    }

    [Fact]
    public void Office_session_policy_read_stays_without_a_permission() =>
        Assert.Empty(EffectivePermissions(typeof(SessionPolicyController), nameof(SessionPolicyController.Get)));

    [Theory]
    [InlineData(nameof(OnboardingAdminController.List))]
    [InlineData(nameof(OnboardingAdminController.Summary))]
    [InlineData(nameof(OnboardingAdminController.Detail))]
    [InlineData(nameof(OnboardingAdminController.Resume))]
    [InlineData(nameof(OnboardingAdminController.UpdateAndResume))]
    [InlineData(nameof(OnboardingAdminController.ForceComplete))]
    [InlineData(nameof(OnboardingAdminController.ResendReceipt))]
    [InlineData(nameof(OnboardingAdminController.ReplayPaymentLinks))]
    [InlineData(nameof(OnboardingAdminController.ResendRegistrationEmail))]
    [InlineData(nameof(OnboardingAdminController.Reactivate))]
    public void Onboarding_admin_actions_require_onboarding_manage(string action) =>
        AssertSinglePermission<OnboardingAdminController>(action, PlatformPermissions.OnboardingManage);

    [Fact]
    public void Cancel_and_refund_requires_onboarding_refund() =>
        AssertSinglePermission<OnboardingAdminController>(
            nameof(OnboardingAdminController.CancelAndRefund),
            PlatformPermissions.OnboardingRefund
        );

    [Fact]
    public void Every_onboarding_admin_action_is_covered()
    {
        var actions = Actions(typeof(OnboardingAdminController)).Select(m => m.Name).Order().ToArray();

        Assert.Equal(11, actions.Length);
    }

    [Fact]
    public void Reproject_user_requires_operations_repair() =>
        AssertSinglePermission<PermissionsAdminController>(
            nameof(PermissionsAdminController.ReprojectUser),
            PlatformPermissions.OperationsRepair
        );

    [Fact]
    public void Restore_tenant_admin_requires_operations_repair() =>
        AssertSinglePermission<PermissionsAdminController>(
            nameof(PermissionsAdminController.RestoreTenantAdmin),
            PlatformPermissions.OperationsRepair
        );

    [Fact]
    public void No_auth_controller_requires_the_borrowed_onboarding_admin_permission()
    {
        var offenders = typeof(TermsVersionsController)
            .Assembly.GetTypes()
            .Where(t => typeof(ControllerBase).IsAssignableFrom(t) && !t.IsAbstract)
            .SelectMany(t => Actions(t).Select(m => (t, m)))
            .Where(x => EffectivePermissions(x.t, x.m.Name).Contains(PermissionCatalog.OnboardingAdminManage))
            .Select(x => $"{x.t.Name}.{x.m.Name}")
            .ToArray();

        Assert.Empty(offenders);
    }

    private static void AssertSinglePermission<TController>(string action, string permission) =>
        Assert.Equal([permission], EffectivePermissions(typeof(TController), action));

    private static string[] EffectivePermissions(Type controller, string action)
    {
        var method = Actions(controller).Single(m => m.Name == action);

        return controller
            .GetCustomAttributes<HasPermissionAttribute>(inherit: true)
            .Concat(method.GetCustomAttributes<HasPermissionAttribute>(inherit: true))
            .Select(a => a.Policy!["perm:".Length..])
            .ToArray();
    }

    private static IEnumerable<MethodInfo> Actions(Type controller) =>
        controller
            .GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .Where(m => m.GetCustomAttributes<HttpMethodAttribute>(inherit: true).Any());
}
