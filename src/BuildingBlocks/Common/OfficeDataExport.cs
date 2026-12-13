using System.Globalization;

namespace BuildingBlocks.Common;

/// <summary>Una hoja de la exportación de la oficina: nombre del CSV, encabezados y filas ya como texto.</summary>
public sealed record OfficeExportTable(
    string EntryName,
    IReadOnlyList<string> Headers,
    IReadOnlyList<IReadOnlyList<string?>> Rows
);

/// <summary>
/// CP-08 (D-45): exportación de solo lectura de un módulo de la oficina. Con una hoja sale un CSV; con varias, un ZIP
/// de CSVs con el mismo nombre base.
/// </summary>
public sealed record OfficeDataExport(string BaseName, IReadOnlyList<OfficeExportTable> Tables)
{
    public int RowCount => Tables.Sum(table => table.Rows.Count);
}

/// <summary>Celdas de las exportaciones de la oficina: texto sin fórmulas y fechas e importes invariantes.</summary>
public static class OfficeExportCells
{
    /// <summary>Texto libre que empieza como fórmula se neutraliza para que una hoja de cálculo no lo ejecute.</summary>
    public static string? Text(string? value) =>
        value is { Length: > 0 } && value[0] is '=' or '+' or '-' or '@' or '\t' or '\r' ? "'" + value : value;

    public static string Utc(DateTime value) =>
        DateTime.SpecifyKind(value, DateTimeKind.Utc).ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);

    public static string? Utc(DateTime? value) => value is { } utc ? Utc(utc) : null;

    public static string? Day(DateOnly? value) => value?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    /// <summary>Centavos como importe decimal: 12345 → «123.45».</summary>
    public static string Cents(long cents) => (cents / 100m).ToString("0.00", CultureInfo.InvariantCulture);

    public static string Amount(decimal value) => value.ToString("0.00", CultureInfo.InvariantCulture);

    public static string Number(long value) => value.ToString(CultureInfo.InvariantCulture);

    public static string? Id(Guid? value) => value is { } id && id != Guid.Empty ? id.ToString() : null;

    public static string Flag(bool value) => value ? "yes" : "no";
}
