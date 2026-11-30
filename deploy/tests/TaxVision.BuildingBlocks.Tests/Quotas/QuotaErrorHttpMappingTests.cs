using BuildingBlocks.Quotas;
using BuildingBlocks.Web.Results;
using Microsoft.AspNetCore.Http;
using Xunit;

namespace TaxVision.BuildingBlocks.Tests.Quotas;

/// <summary>Repetir una operación con otra cantidad o tocar una reserva cerrada es un conflicto (409).</summary>
public sealed class QuotaErrorHttpMappingTests
{
    [Fact]
    public void A_mismatched_operation_is_a_conflict() =>
        Assert.Equal(StatusCodes.Status409Conflict, QuotaErrors.OperationMismatch("k", "op").ToHttpStatusCode());

    [Fact]
    public void A_closed_reservation_is_a_conflict() =>
        Assert.Equal(
            StatusCodes.Status409Conflict,
            QuotaErrors.ReservationNotOpen("k", "op", QuotaReservationStatus.Released).ToHttpStatusCode()
        );

    [Fact]
    public void A_missing_reservation_is_not_found() =>
        Assert.Equal(StatusCodes.Status404NotFound, QuotaErrors.ReservationNotFound("k", "op").ToHttpStatusCode());
}
