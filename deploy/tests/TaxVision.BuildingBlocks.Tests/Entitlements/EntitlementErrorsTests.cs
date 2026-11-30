using BuildingBlocks.Entitlements;
using BuildingBlocks.Web.Results;
using Microsoft.AspNetCore.Http;
using Xunit;

namespace TaxVision.BuildingBlocks.Tests.Entitlements;

/// <summary>Una feature fuera del plan es un 403 con la clave en <c>params</c>, como el gate de módulo.</summary>
public sealed class EntitlementErrorsTests
{
    [Fact]
    public void Feature_unavailable_is_a_forbidden_error_with_its_key()
    {
        var error = EntitlementErrors.FeatureUnavailable("feature.external_drive");

        Assert.Equal("Entitlement.FeatureUnavailable", error.Code);
        Assert.Equal("feature.external_drive", error.Params!["key"]);
        Assert.Equal(StatusCodes.Status403Forbidden, error.ToHttpStatusCode());
    }
}
