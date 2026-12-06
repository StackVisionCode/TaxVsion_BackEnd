using System.Reflection;
using BuildingBlocks.Authorization;
using BuildingBlocks.Web.ActorTypeAuthorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Routing;
using TaxVision.Signature.Api.Controllers;

namespace TaxVision.Signature.Tests.Architecture;

/// <summary>
/// El Gateway solo enruta /signature/**: las rutas de plataforma por oficina deben vivir bajo ese
/// prefijo, y los techos de una oficina se tienen que poder leer, no solo escribir.
/// </summary>
public sealed class SignatureAdminControllerTests
{
    [Fact]
    public void Office_routes_live_under_the_signature_prefix()
    {
        var route = typeof(SignatureAdminController).GetCustomAttribute<RouteAttribute>();

        Assert.NotNull(route);
        Assert.StartsWith("signature/", route.Template, StringComparison.Ordinal);
    }

    [Fact]
    public void Signature_constraints_of_an_office_can_be_read()
    {
        var reads = typeof(SignatureAdminController)
            .GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .SelectMany(method => method.GetCustomAttributes<HttpGetAttribute>())
            .Select(attribute => attribute.Template);

        Assert.Contains("signature-constraints", reads);
    }

    // Reparaciones de plataforma: permiso de reparación, no el de techos.
    [Theory]
    [InlineData(nameof(SignatureAdminController.ReassignSealedOwners))]
    [InlineData(nameof(SignatureAdminController.RedeclareFileSources))]
    [InlineData(nameof(SignatureAdminController.BackfillPortalCopies))]
    [InlineData(nameof(SignatureAdminController.ReconcileCompletion))]
    [InlineData(nameof(SignatureAdminController.Reseal))]
    [InlineData(nameof(SignatureAdminController.BackfillSealedAuditLines))]
    [InlineData(nameof(SignatureAdminController.BackfillCompletedAuditLines))]
    public void Repairs_require_operations_repair(string action) =>
        Assert.Equal([PlatformPermissions.OperationsRepair], Permissions(action));

    [Theory]
    [InlineData(nameof(SignatureAdminController.GetConstraints))]
    [InlineData(nameof(SignatureAdminController.UpdateConstraints))]
    public void Constraints_keep_their_permission(string action) =>
        Assert.Equal([SignaturePermissions.PlanConstraintsManage], Permissions(action));

    // Permisos efectivos: los de la clase y los del método se exigen juntos.
    private static string[] Permissions(string action) =>
        typeof(SignatureAdminController)
            .GetCustomAttributes<HasPermissionAttribute>(inherit: true)
            .Concat(
                typeof(SignatureAdminController)
                    .GetMethod(action)!
                    .GetCustomAttributes<HasPermissionAttribute>(inherit: true)
            )
            .Select(a => a.Policy![HasPermissionAttribute.PolicyPrefix.Length..])
            .ToArray();
}
