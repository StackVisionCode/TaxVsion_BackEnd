using System.Reflection;
using BuildingBlocks.ActorTypeAuthorization;
using BuildingBlocks.Web.ActorTypeAuthorization;
using TaxVision.Billing.Api.Controllers;
using Xunit;

namespace TaxVision.Billing.Tests.Api;

// F3-04 (PW-14, D-35): anular una factura es solo del administrador de la oficina; el pago manual sigue abierto.
public sealed class InvoicesControllerVoidTests
{
    // Reemitir anula la original: misma regla que anular.
    [Theory]
    [InlineData(nameof(InvoicesController.Void))]
    [InlineData(nameof(InvoicesController.Reissue))]
    public void Only_an_office_administrator_voids_an_invoice(string action)
    {
        var actors = typeof(InvoicesController).GetMethod(action)!.GetCustomAttribute<AllowActorTypesAttribute>();

        Assert.NotNull(actors);
        Assert.Equal([ActorType.TenantAdmin], actors.ActorTypes);
    }

    [Fact]
    public void Recording_a_manual_payment_keeps_the_controller_rule()
    {
        var method = typeof(InvoicesController)
            .GetMethods()
            .Single(m => m.Name.Contains("ManualPayment", StringComparison.Ordinal) && m.IsPublic);

        Assert.Null(method.GetCustomAttribute<AllowActorTypesAttribute>());
    }
}
