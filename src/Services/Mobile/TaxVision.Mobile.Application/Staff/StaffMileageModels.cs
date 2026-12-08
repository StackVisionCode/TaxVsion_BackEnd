using System.Globalization;
using System.Text;
using BuildingBlocks.Common;
using TaxVision.Mobile.Application.Trips;
using TaxVision.Mobile.Application.Vehicles;
using TaxVision.Mobile.Domain.Trips;

namespace TaxVision.Mobile.Application.Staff;

/// <summary>Quién pide y de qué cliente. La oficina y el usuario salen del token.</summary>
public sealed record StaffCustomerScope(Guid TenantId, Guid StaffUserId, bool CanViewAllCustomers, Guid CustomerId);

/// <summary>¿El cliente está asignado a este miembro del personal? La implementa Infrastructure con la proyección.</summary>
public interface IStaffCustomerAssignments
{
    Task<bool> IsAssignedAsync(Guid tenantId, Guid userId, Guid customerId, CancellationToken ct);
}

/// <summary>Lecturas del personal: proyecciones ligeras, sin cargar agregados ni puntos para sumar.</summary>
public interface IStaffMileageReader
{
    Task<PagedResult<StaffTripRow>> ListTripsAsync(StaffTripListRequest request, CancellationToken ct);
    Task<IReadOnlyList<StaffTripRow>> TripsInRangeAsync(
        Guid tenantId,
        Guid customerId,
        DateTime fromUtc,
        DateTime toUtc,
        Guid? vehicleId,
        CancellationToken ct
    );
    Task<StaffTripRow?> FindTripAsync(Guid tenantId, Guid customerId, Guid tripId, CancellationToken ct);

    /// <summary>Tarifas de reembolso de la oficina.</summary>
    Task<IReadOnlyList<RatePeriod>> OfficeRatesAsync(Guid tenantId, CancellationToken ct);
    Task<IReadOnlyList<VehicleResponse>> VehiclesAsync(Guid tenantId, Guid customerId, CancellationToken ct);
    void Log(StaffMileageAccessLog entry);
}

public sealed record StaffTripListRequest(
    Guid TenantId,
    Guid CustomerId,
    DateTime FromUtc,
    DateTime ToUtc,
    string? Purpose,
    TripStatus? Status,
    Guid? VehicleId,
    int Page,
    int Size
);

/// <summary>
/// Columnas de un viaje que necesita el personal (nunca sus puntos). <c>RatePerMile</c> y <c>Currency</c> son el
/// reembolso guardado; lo que empieza por Deduction, la tasa del IRS fijada.
/// </summary>
public sealed record StaffTripRow(
    Guid Id,
    Guid VehicleId,
    string VehiclePlate,
    TripStatus Status,
    string Purpose,
    string? Notes,
    DateTime StartedAtUtc,
    DateTime? EndedAtUtc,
    double DistanceMeters,
    double ActiveDurationSeconds,
    double MaxSpeedMetersPerSecond,
    decimal? RatePerMile,
    string? Currency,
    DateTime? CoordinatesPurgedAtUtc,
    int PointCount,
    Guid? DeductionRateId,
    decimal? DeductionRatePerMile,
    decimal? DeductionAmount,
    double? RouteGapMeters,
    long LastPointSequence
)
{
    public TripDeductionFacts DeductionFacts() =>
        new(Purpose, Status, StartedAtUtc, DistanceMeters, DeductionRateId, DeductionRatePerMile, DeductionAmount);

    public OfficeReimbursement? Reimbursement(IReadOnlyList<RatePeriod> officeRates, StandardRateBook book) =>
        OfficeReimbursement.For(DeductionFacts(), RatePerMile, Currency, book.LocalDate(StartedAtUtc), officeRates);
}

/// <summary>
/// <c>RatePerMile</c> a <c>RateSource</c> repiten la deducción del IRS para el CRM ya desplegado; el nuevo lee
/// <c>Deduction</c> y <c>Reimbursement</c> (lo que paga la oficina).
/// </summary>
public sealed record StaffTripResponse(
    Guid Id,
    Guid VehicleId,
    string VehiclePlate,
    TripStatus Status,
    string Purpose,
    string? Notes,
    DateTime StartedAtUtc,
    DateTime? EndedAtUtc,
    double DistanceMeters,
    double ActiveDurationSeconds,
    double MaxSpeedMetersPerSecond,
    decimal? RatePerMile,
    string? Currency,
    decimal? EstimatedAmount,
    string? RateSource,
    bool RouteRemoved,
    int PointCount,
    TripDeductionResponse Deduction,
    OfficeReimbursement? Reimbursement,
    bool RouteIncomplete
)
{
    public static StaffTripResponse From(StaffTripRow row, IReadOnlyList<RatePeriod> officeRates, StandardRateBook book)
    {
        var deduction = book.Resolve(row.DeductionFacts());
        return new(
            row.Id,
            row.VehicleId,
            row.VehiclePlate,
            row.Status,
            row.Purpose,
            row.Notes,
            row.StartedAtUtc,
            row.EndedAtUtc,
            row.DistanceMeters,
            row.ActiveDurationSeconds,
            row.MaxSpeedMetersPerSecond,
            deduction.RatePerMile,
            deduction.Amount is null ? null : StandardMileageRate.UsDollar,
            deduction.Amount,
            deduction.Amount is null ? null : "Standard",
            row.CoordinatesPurgedAtUtc.HasValue,
            row.PointCount,
            TripDeductionResponse.From(deduction, book),
            row.Reimbursement(officeRates, book),
            TripRouteQuality.IsIncomplete(row.DistanceMeters, row.RouteGapMeters, row.LastPointSequence)
        );
    }
}

/// <summary>Con customers.view_all, cualquier cliente de la oficina; sin él, solo los asignados.</summary>
public static class StaffCustomerAccess
{
    public static async Task<bool> CanSeeAsync(
        StaffCustomerScope scope,
        IStaffCustomerAssignments assignments,
        CancellationToken ct
    ) =>
        scope.CustomerId != Guid.Empty
        && (
            scope.CanViewAllCustomers
            || await assignments.IsAssignedAsync(scope.TenantId, scope.StaffUserId, scope.CustomerId, ct)
        );
}
