using System.Globalization;
using System.Text;
using TaxVision.Mobile.Domain.Trips;

namespace TaxVision.Mobile.Application.Staff;

public sealed record StaffTripsExport(string FileName, string Content);

/// <summary>CSV del registro del año (solo terminados). Neutraliza lo que una hoja de cálculo ejecutaría como fórmula.</summary>
public static class StaffTripsCsv
{
    public const string Header =
        "Date,Purpose,Notes,Vehicle,Miles,Duration (min),IRS rate per mile,Estimated deduction (USD),Deduction status,"
        + "IRS document,Rate valid from,Rate valid to,Rate version,Office reimbursement per mile,Office reimbursement,"
        + "Reimbursement currency";

    public static string Write(
        IReadOnlyList<StaffTripRow> rows,
        IReadOnlyList<RatePeriod> officeRates,
        StandardRateBook book
    )
    {
        var csv = new StringBuilder(Header).Append("\r\n");
        foreach (var row in rows.Where(r => r.Status == TripStatus.Completed).OrderBy(r => r.StartedAtUtc))
            csv.Append(string.Join(',', Fields(row, officeRates, book).Select(Field))).Append("\r\n");
        return csv.ToString();
    }

    private static string[] Fields(StaffTripRow row, IReadOnlyList<RatePeriod> officeRates, StandardRateBook book)
    {
        var deduction = book.Resolve(row.DeductionFacts());
        var reimbursement = row.Reimbursement(officeRates, book);
        return
        [
            Day(book.LocalDate(row.StartedAtUtc)),
            row.Purpose,
            row.Notes ?? "",
            row.VehiclePlate,
            (row.DistanceMeters / MileageAmount.MetersPerMile).ToString("0.00", CultureInfo.InvariantCulture),
            (row.ActiveDurationSeconds / 60).ToString("0", CultureInfo.InvariantCulture),
            Number(deduction.RatePerMile, "0.000#"),
            Number(deduction.Amount, "0.00"),
            StatusText(deduction),
            deduction.Rate?.Source ?? "",
            Day(deduction.Rate?.EffectiveFrom),
            Day(deduction.Rate is { } rate ? book.EffectiveTo(rate) : null),
            deduction.Rate?.Version.ToString(CultureInfo.InvariantCulture) ?? "",
            Number(reimbursement?.RatePerMile, "0.000#"),
            Number(reimbursement?.Amount, "0.00"),
            reimbursement?.Currency ?? "",
        ];
    }

    private static string StatusText(TripDeduction deduction) =>
        deduction.Status switch
        {
            TripDeductionStatus.Calculated when deduction.CalculatedLater => "Estimated later",
            TripDeductionStatus.Calculated => "Estimated",
            TripDeductionStatus.NotDeductible => "Personal (not deductible)",
            _ => "No IRS rate for this date",
        };

    private static string Day(DateOnly? date) => date?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "";

    private static string Number(decimal? value, string format) =>
        value?.ToString(format, CultureInfo.InvariantCulture) ?? "";

    private static string Field(string value)
    {
        if (value.Length > 0 && value[0] is '=' or '+' or '-' or '@' or '\t' or '\r')
            value = "'" + value;
        return value.IndexOfAny([',', '"', '\r', '\n']) >= 0 ? "\"" + value.Replace("\"", "\"\"") + "\"" : value;
    }
}
