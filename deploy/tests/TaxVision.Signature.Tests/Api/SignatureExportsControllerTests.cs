using System.Reflection;
using System.Security.Claims;
using BuildingBlocks.ActorTypeAuthorization;
using BuildingBlocks.Authorization;
using BuildingBlocks.Web.ActorTypeAuthorization;
using BuildingBlocks.Web.RateLimiting;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Routing;
using TaxVision.Signature.Api.Controllers;

namespace TaxVision.Signature.Tests.Api;

/// <summary>ZIP de PDF firmados: solo el TenantAdmin con el permiso de exportación; el operador nunca.</summary>
public sealed class SignatureExportsControllerTests
{
    private static readonly MethodInfo Action = typeof(SignatureExportsController).GetMethod(
        nameof(SignatureExportsController.SignedDocuments)
    )!;

    [Fact]
    public void Requires_document_export_and_tenant_admin()
    {
        Assert.Contains(
            typeof(SignatureExportsController).GetCustomAttributes<AuthorizeAttribute>(inherit: true),
            a => a.GetType() == typeof(AuthorizeAttribute)
        );
        Assert.Equal([SignaturePermissions.DocumentExport], Permissions());
        Assert.Equal([ActorType.TenantAdmin], ActorTypes());
        Assert.Equal("signature.i.document_export", Action.GetCustomAttribute<RateLimitAttribute>()?.PolicyName);
    }

    [Fact]
    public void Operator_is_rejected()
    {
        var deny = Attribute<DenyPlatformAdminAttribute>();
        Assert.NotNull(deny);

        var operatorContext = Context("PlatformAdmin");
        deny.OnAuthorization(operatorContext);
        Assert.Equal(StatusCodes.Status403Forbidden, Assert.IsType<ObjectResult>(operatorContext.Result).StatusCode);

        var adminContext = Context("TenantAdmin");
        deny.OnAuthorization(adminContext);
        Assert.Null(adminContext.Result);
    }

    private static T? Attribute<T>()
        where T : Attribute =>
        Action.GetCustomAttribute<T>(inherit: true)
        ?? typeof(SignatureExportsController).GetCustomAttribute<T>(inherit: true);

    // Permisos efectivos: los de la clase y los del método se exigen juntos.
    private static string[] Permissions() =>
        typeof(SignatureExportsController)
            .GetCustomAttributes<HasPermissionAttribute>(inherit: true)
            .Concat(Action.GetCustomAttributes<HasPermissionAttribute>(inherit: true))
            .Select(a => a.Policy![HasPermissionAttribute.PolicyPrefix.Length..])
            .ToArray();

    private static ActorType[] ActorTypes() =>
        (
            Action.GetCustomAttribute<AllowActorTypesAttribute>()
            ?? typeof(SignatureExportsController).GetCustomAttribute<AllowActorTypesAttribute>()
        )!.ActorTypes.ToArray();

    private static AuthorizationFilterContext Context(string actorType) =>
        new(
            new ActionContext(
                new DefaultHttpContext
                {
                    User = new ClaimsPrincipal(
                        new ClaimsIdentity(
                            [new Claim("actor_type", actorType), new Claim(ClaimTypes.Role, actorType)],
                            "test"
                        )
                    ),
                },
                new RouteData(),
                new ActionDescriptor()
            ),
            []
        );
}
