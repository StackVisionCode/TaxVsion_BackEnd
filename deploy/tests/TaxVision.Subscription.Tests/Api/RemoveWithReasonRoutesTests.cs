using System.Reflection;
using Microsoft.AspNetCore.Mvc;
using TaxVision.Subscription.Api.Controllers.Admin;

namespace TaxVision.Subscription.Tests.Api;

/// <summary>
/// V2-F6-L13: quitar una excepción o terminar un descuento también se pide por <c>POST …/remove</c> con el motivo en
/// el cuerpo, además del <c>DELETE</c> con cuerpo que algunos proxies descartan.
/// </summary>
public sealed class RemoveWithReasonRoutesTests
{
    [Theory]
    [InlineData(typeof(AdminEntitlementOverridesController), "RemoveWithReason", "{key}/remove")]
    [InlineData(typeof(AdminEntitlementOverridesController), "RemoveFeatureWithReason", "features/{key}/remove")]
    [InlineData(typeof(AdminSubscriptionDiscountController), "EndWithReason", "remove")]
    public void Remove_accepts_post_with_reason(Type controller, string action, string template)
    {
        var method = controller.GetMethod(action, BindingFlags.Public | BindingFlags.Instance);

        Assert.NotNull(method);
        Assert.Equal(template, method!.GetCustomAttribute<HttpPostAttribute>()?.Template);
        Assert.Contains(method.GetParameters(), p => p.GetCustomAttribute<FromBodyAttribute>() is not null);
    }
}
