using System.Reflection;
using Microsoft.AspNetCore.Mvc;
using TaxVision.CloudStorage.Api.Controllers;

namespace TaxVision.CloudStorage.Tests.Api;

/// <summary>La contraseña de un enlace no viaja en la dirección: quedaba escrita en los logs y en el historial.</summary>
public sealed class PublicShareControllerTests
{
    [Fact]
    public void No_public_share_endpoint_takes_the_password_from_the_url()
    {
        var fromUrl = typeof(PublicShareController)
            .GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .SelectMany(method => method.GetParameters().Select(parameter => (method, parameter)))
            .Where(x => x.parameter.GetCustomAttribute<FromQueryAttribute>() is not null)
            .Where(x => x.parameter.Name!.Contains("password", StringComparison.OrdinalIgnoreCase))
            .Select(x => x.method.Name)
            .ToList();

        Assert.Empty(fromUrl);
    }
}
