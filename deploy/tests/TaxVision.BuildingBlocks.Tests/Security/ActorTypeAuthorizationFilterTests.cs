using System.Reflection;
using System.Security.Claims;
using BuildingBlocks.ActorTypeAuthorization;
using BuildingBlocks.Web.ActorTypeAuthorization;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using TaxVision.BuildingBlocks.Tests.ActorTypeAuthorization;
using Xunit;

namespace TaxVision.BuildingBlocks.Tests.Security;

[Collection(TaxVision.BuildingBlocks.Tests.ActorTypeAuthorization.AuthorizationMetricsCollection.Name)]
public sealed class ActorTypeAuthorizationFilterTests
{
    [Fact]
    public void Blocks_when_action_has_no_AllowActorTypes_declared()
    {
        var context = BuildContext(nameof(FakeController.Undeclared), typeof(FakeController), ActorType.TenantEmployee);

        Authorize(context);

        // A5 — sigue bloqueando (fail-closed), pero con un código propio: un endpoint sin declarar es un
        // bug del backend, no una denegación legítima, y hay que poder alertarlo aparte.
        AssertDenied(context, AuthorizationDenial.ActorTypeNotDeclared);
    }

    /// <summary>
    /// A5 — el filtro ya no devuelve <c>ForbidResult</c> (403 con el cuerpo VACÍO, indistinguible de
    /// cualquier otra capa desde el frontend) sino el cuerpo RFC 9457 con <c>code</c> y <c>reason</c>.
    /// </summary>
    private static void AssertDenied(AuthorizationFilterContext context, AuthorizationDenial expected)
    {
        var result = Assert.IsType<ObjectResult>(context.Result);
        Assert.Equal(StatusCodes.Status403Forbidden, result.StatusCode);
        Assert.Contains("application/problem+json", result.ContentTypes);

        var problem = Assert.IsType<ProblemDetails>(result.Value);
        Assert.Equal(expected.Code, problem.Extensions["code"]);
        Assert.Equal(expected.Reason, problem.Extensions["reason"]);
        // Compatibilidad: los frontends desplegados leen {code, message}.
        Assert.Equal(problem.Detail, problem.Extensions["message"]);
    }

    [Fact]
    public void Allows_when_actor_type_is_in_the_declared_set()
    {
        var context = BuildContext(nameof(FakeController.StaffOnly), typeof(FakeController), ActorType.TenantAdmin);

        Authorize(context);

        Assert.Null(context.Result);
    }

    [Fact]
    public void Blocks_when_actor_type_is_not_in_the_declared_set()
    {
        var context = BuildContext(nameof(FakeController.StaffOnly), typeof(FakeController), ActorType.CustomerPortal);

        Authorize(context);

        AssertDenied(context, AuthorizationDenial.ActorTypeNotAllowed);
    }

    [Fact]
    public void Blocks_when_the_actor_type_claim_is_missing_entirely()
    {
        var context = BuildContext(nameof(FakeController.StaffOnly), typeof(FakeController), actorType: null);

        Authorize(context);

        AssertDenied(context, AuthorizationDenial.ActorTypeNotAllowed);
    }

    [Fact]
    public void Skips_AllowAnonymous_actions_even_without_a_declared_actor_type()
    {
        var context = BuildContext(nameof(FakeController.Anonymous), typeof(FakeController), actorType: null);

        Authorize(context);

        Assert.Null(context.Result);
    }

    [Fact]
    public void PlatformAdmin_always_passes_even_when_not_in_the_declared_set()
    {
        var context = BuildContext(nameof(FakeController.StaffOnly), typeof(FakeController), ActorType.PlatformAdmin);

        Authorize(context);

        Assert.Null(context.Result);
    }

    [Fact]
    public void Falls_back_to_the_AllowActorTypes_declared_on_the_controller_when_the_method_has_none()
    {
        var context = BuildContext(
            nameof(CustomerOnlyController.Index),
            typeof(CustomerOnlyController),
            ActorType.CustomerPortal
        );

        Authorize(context);

        Assert.Null(context.Result);
    }

    [Fact]
    public void Skips_AuthorizedByCapabilityToken_actions_even_without_a_declared_actor_type()
    {
        // Caso real: TenantController.Create — el ticket firmado de registro no lleva
        // actor_type (no es una identidad persistente), pero la policy "TenantRegistration"
        // (Capa 3, aplicada por UseAuthorization() antes de que este filtro corra) ya lo
        // autorizó. El atributo exime a la Capa 2, no reemplaza ni relaja la Capa 3.
        var context = BuildContext(
            nameof(FakeController.CapabilityTokenAuthorized),
            typeof(FakeController),
            actorType: null
        );

        Authorize(context);

        Assert.Null(context.Result);
    }

    [Fact]
    public void Falls_back_to_AuthorizedByCapabilityToken_declared_on_the_controller_when_the_method_has_none()
    {
        var context = BuildContext(
            nameof(CapabilityTokenController.Index),
            typeof(CapabilityTokenController),
            actorType: null
        );

        Authorize(context);

        Assert.Null(context.Result);
    }

    // --- Regresión Fase 7.2 (aislamiento cross-actor) — StaffOnly/CustomerOnly ya prueban un
    // sentido cada uno arriba; estos 2 casos cubren el sentido inverso de cada uno, así que
    // ningún actor type queda sin probar cruzando la frontera del otro.

    [Theory]
    [InlineData(ActorType.TenantEmployee)]
    [InlineData(ActorType.TenantAdmin)]
    public void Blocks_staff_actor_types_from_a_CustomerPortal_only_controller(ActorType actorType)
    {
        var context = BuildContext(nameof(CustomerOnlyController.Index), typeof(CustomerOnlyController), actorType);

        Authorize(context);

        AssertDenied(context, AuthorizationDenial.ActorTypeNotAllowed);
    }

    // Service (M2M, client_credentials) es un actor type real (ver ActorType.cs) usado por
    // endpoints como Scribe.RenderController — a diferencia de
    // PlatformAdmin, NO tiene bypass implícito: si un endpoint no lo declara, un client de servicio
    // queda bloqueado igual que cualquier otro actor type no declarado.

    [Fact]
    public void Blocks_Service_actor_from_a_staff_only_action_that_does_not_declare_it()
    {
        var context = BuildContext(nameof(FakeController.StaffOnly), typeof(FakeController), ActorType.Service);

        Authorize(context);

        AssertDenied(context, AuthorizationDenial.ActorTypeNotAllowed);
    }

    [Theory]
    [InlineData(ActorType.TenantEmployee)]
    [InlineData(ActorType.TenantAdmin)]
    [InlineData(ActorType.CustomerPortal)]
    public void Blocks_human_actor_types_from_a_Service_only_action(ActorType actorType)
    {
        var context = BuildContext(nameof(FakeController.ServiceOnly), typeof(FakeController), actorType);

        Authorize(context);

        AssertDenied(context, AuthorizationDenial.ActorTypeNotAllowed);
    }

    [Fact]
    public void Allows_Service_actor_when_explicitly_declared()
    {
        var context = BuildContext(nameof(FakeController.ServiceOnly), typeof(FakeController), ActorType.Service);

        Authorize(context);

        Assert.Null(context.Result);
    }

    // V2-F1-L14: el «pasa todo» del operador obedece el modo (B1).
    [Fact]
    public void Legacy_lets_operator_pass()
    {
        var context = BuildContext(
            nameof(FakeController.StaffOnly),
            typeof(FakeController),
            ActorType.PlatformAdmin,
            PlatformBypassTestKit.Mode(PlatformBypassLevel.Legacy)
        );

        Authorize(context);

        Assert.Null(context.Result);
    }

    [Fact]
    public void Observe_lets_operator_pass_and_records_would_deny()
    {
        var logger = new PlatformBypassTestKit.CollectingLogger<PlatformBypassMode>();
        var context = BuildContext(
            nameof(FakeController.StaffOnly),
            typeof(FakeController),
            ActorType.PlatformAdmin,
            PlatformBypassTestKit.Mode(PlatformBypassLevel.Observe, logger)
        );

        Authorize(context);

        Assert.Null(context.Result);
        Assert.Contains(logger.Messages, message => message.Contains("authz.platform_bypass.would_deny"));
    }

    [Fact]
    public void Enforce_denies_operator_without_permission()
    {
        var context = BuildContext(
            nameof(FakeController.StaffOnly),
            typeof(FakeController),
            ActorType.PlatformAdmin,
            PlatformBypassTestKit.Mode(PlatformBypassLevel.Enforce)
        );

        Authorize(context);

        AssertDenied(context, AuthorizationDenial.ActorTypeNotAllowed);
    }

    [Fact]
    public void Enforce_keeps_operator_on_actions_that_declare_platform_admin()
    {
        var logger = new PlatformBypassTestKit.CollectingLogger<PlatformBypassMode>();
        var context = BuildContext(
            nameof(FakeController.StaffAndOperators),
            typeof(FakeController),
            ActorType.PlatformAdmin,
            PlatformBypassTestKit.Mode(PlatformBypassLevel.Enforce, logger)
        );

        Authorize(context);

        Assert.Null(context.Result);
        Assert.Empty(logger.Messages);
    }

    [Fact]
    public void Enforce_does_not_change_office_actors()
    {
        var context = BuildContext(
            nameof(FakeController.StaffOnly),
            typeof(FakeController),
            ActorType.TenantAdmin,
            PlatformBypassTestKit.Mode(PlatformBypassLevel.Enforce)
        );

        Authorize(context);

        Assert.Null(context.Result);
    }

    private static void Authorize(AuthorizationFilterContext context) =>
        new ActorTypeAuthorizationFilter().OnAuthorization(context);

    private static AuthorizationFilterContext BuildContext(
        string methodName,
        Type controllerType,
        ActorType? actorType,
        PlatformBypassMode? bypassMode = null
    )
    {
        var descriptor = new ControllerActionDescriptor
        {
            MethodInfo = controllerType.GetMethod(methodName)!,
            ControllerTypeInfo = controllerType.GetTypeInfo(),
        };

        // RBAC Fase 10: ActorTypeAuthorizationFilter ahora resuelve AuthorizationMetrics vía
        // RequestServices para el counter authz.decision — sin este provider mínimo,
        // RequestServices queda null (DefaultHttpContext no lo setea por su cuenta).
        var collection = new ServiceCollection().AddSingleton<AuthorizationMetrics>();
        if (bypassMode is not null)
            collection.AddSingleton(bypassMode);
        var services = collection.BuildServiceProvider();
        var httpContext = new DefaultHttpContext { User = BuildPrincipal(actorType), RequestServices = services };
        var actionContext = new ActionContext(httpContext, new RouteData(), descriptor);
        return new AuthorizationFilterContext(actionContext, []);
    }

    private static ClaimsPrincipal BuildPrincipal(ActorType? actorType)
    {
        if (actorType is null)
            return new ClaimsPrincipal(new ClaimsIdentity());

        return new ClaimsPrincipal(
            new ClaimsIdentity(
                [new Claim(ClaimNames.ActorType, actorType.Value.ToString())],
                authenticationType: "Test"
            )
        );
    }

    private sealed class FakeController
    {
        [AllowActorTypes(ActorType.TenantEmployee, ActorType.TenantAdmin)]
        public void StaffOnly() { }

        [AllowActorTypes(ActorType.Service)]
        public void ServiceOnly() { }

        [AllowActorTypes(ActorType.TenantAdmin, ActorType.PlatformAdmin)]
        public void StaffAndOperators() { }

        public void Undeclared() { }

        [AllowAnonymous]
        public void Anonymous() { }

        [AuthorizedByCapabilityToken]
        public void CapabilityTokenAuthorized() { }
    }

    [AllowActorTypes(ActorType.CustomerPortal)]
    private sealed class CustomerOnlyController
    {
        public void Index() { }
    }

    [AuthorizedByCapabilityToken]
    private sealed class CapabilityTokenController
    {
        public void Index() { }
    }
}
