using System.Reflection;
using BuildingBlocks.Web.ActorTypeAuthorization;
using TaxVision.Correspondence.Api.Controllers;
using Xunit;

namespace TaxVision.Correspondence.Tests.Api;

/// <summary>SP-36: un operador de plataforma no entra a DraftsController (la oficina sale de su propio token).</summary>
public sealed class DraftsControllerActorTests
{
    [Fact]
    public void Operator_is_rejected() =>
        Assert.NotNull(typeof(DraftsController).GetCustomAttribute<DenyPlatformAdminAttribute>());
}
