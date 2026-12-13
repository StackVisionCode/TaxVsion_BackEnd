using System.Reflection;
using BuildingBlocks.Web.ActorTypeAuthorization;
using TaxVision.Billing.Api.Controllers;
using Xunit;

namespace TaxVision.Billing.Tests.Api;

/// <summary>SP-36: un operador de plataforma no entra a InvoicesController (la oficina sale de su propio token).</summary>
public sealed class InvoicesControllerActorTests
{
    [Fact]
    public void Operator_is_rejected() =>
        Assert.NotNull(typeof(InvoicesController).GetCustomAttribute<DenyPlatformAdminAttribute>());
}
