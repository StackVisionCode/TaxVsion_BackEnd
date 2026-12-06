using System.Reflection;
using Microsoft.AspNetCore.Mvc;
using TaxVision.Documents.Api.Controllers;
using Xunit;

namespace TaxVision.Documents.Tests.Api;

/// <summary>La marca de la oficina es una ruta de oficina: el alias <c>internal/</c> sobraba (sin llamadores).</summary>
public sealed class InternalDocumentBrandingControllerTests
{
    [Fact]
    public void Internal_alias_route_is_removed() =>
        Assert.Equal(
            ["documents/branding"],
            typeof(InternalDocumentBrandingController).GetCustomAttributes<RouteAttribute>().Select(r => r.Template)
        );
}
