using BuildingBlocks.Results;
using Microsoft.AspNetCore.Http;
using TaxVision.Postmaster.Api.Controllers;

namespace TaxVision.Postmaster.Tests.ErrorMapping;

/// <summary>Una supresión que no se puede quitar por su motivo es un conflicto (409), no un pedido mal formado.</summary>
public sealed class PostmasterConflictHttpMappingTests
{
    [Theory]
    [InlineData("SuppressionListEntry.ComplaintNeverLifted")]
    [InlineData("SuppressionListEntry.NotABounce")]
    public void Suppression_reason_conflicts_map_to_409(string code) =>
        Assert.Equal(StatusCodes.Status409Conflict, PostmasterHttpErrors.StatusOf(new Error(code, "x")));

    [Fact]
    public void Other_codes_keep_the_shared_mapping() =>
        Assert.Equal(
            StatusCodes.Status404NotFound,
            PostmasterHttpErrors.StatusOf(new Error("SuppressionListEntry.NotFound", "x"))
        );
}
