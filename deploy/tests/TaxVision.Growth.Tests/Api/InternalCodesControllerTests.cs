using System.Reflection;
using Microsoft.AspNetCore.Authorization;
using TaxVision.Growth.Api.Controllers;
using Xunit;

namespace TaxVision.Growth.Tests.Api;

/// <summary>Ruta interna M2M: solo un token de servicio, nunca uno de operador ni de oficina.</summary>
public sealed class InternalCodesControllerTests
{
    [Fact]
    public void Requires_service_only_policy() =>
        Assert.Contains(
            typeof(InternalCodesController).GetCustomAttributes<AuthorizeAttribute>(inherit: true),
            a => a.Policy == "ServiceOnly"
        );
}
