using System.IO.Compression;
using BuildingBlocks.Common;

namespace BuildingBlocks.Web.Csv;

/// <summary>Archivo listo para servir de una <see cref="OfficeDataExport"/>: un CSV, o un ZIP si trae varias hojas.</summary>
public sealed record OfficeDataExportFileContent(byte[] Content, string ContentType, string FileName);

public static class OfficeDataExportFile
{
    public static OfficeDataExportFileContent Write(OfficeDataExport export, DateTime nowUtc)
    {
        var stamp = nowUtc.ToString("yyyyMMdd", System.Globalization.CultureInfo.InvariantCulture);
        if (export.Tables.Count == 1)
        {
            var table = export.Tables[0];
            return new(CsvWriter.WriteWithBom(table.Headers, table.Rows), "text/csv", $"{export.BaseName}-{stamp}.csv");
        }

        using var buffer = new MemoryStream();
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var table in export.Tables)
            {
                var entry = zip.CreateEntry(table.EntryName, CompressionLevel.Optimal);
                using var stream = entry.Open();
                stream.Write(CsvWriter.WriteWithBom(table.Headers, table.Rows));
            }
        }
        return new(buffer.ToArray(), "application/zip", $"{export.BaseName}-{stamp}.zip");
    }
}
