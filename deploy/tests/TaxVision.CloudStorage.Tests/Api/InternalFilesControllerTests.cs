using System.Reflection;
using Microsoft.AspNetCore.Authorization;
using TaxVision.CloudStorage.Api.Controllers;
using Xunit;

namespace TaxVision.CloudStorage.Tests.Api;

/// <summary>Ruta interna M2M: solo un token de servicio, nunca uno de operador ni de oficina.</summary>
public sealed class InternalFilesControllerTests
{
    [Fact]
    public void Requires_service_only_policy() =>
        Assert.Contains(
            typeof(InternalFilesController).GetCustomAttributes<AuthorizeAttribute>(inherit: true),
            a => a.Policy == "ServiceOnly"
        );
}
