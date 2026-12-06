using System.Reflection;
using Microsoft.AspNetCore.Authorization;
using TaxVision.Inventory.Api.Controllers.Internal;
using Xunit;

namespace TaxVision.Inventory.Tests.Api;

/// <summary>Ruta interna M2M: solo un token de servicio, nunca uno de operador ni de oficina.</summary>
public sealed class InternalStockControllerTests
{
    [Fact]
    public void Requires_service_only_policy() =>
        Assert.Contains(
            typeof(InternalStockController).GetCustomAttributes<AuthorizeAttribute>(inherit: true),
            a => a.Policy == "ServiceOnly"
        );
}
