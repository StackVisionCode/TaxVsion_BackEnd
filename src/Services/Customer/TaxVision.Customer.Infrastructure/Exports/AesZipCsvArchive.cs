using System.Globalization;
using System.Text;
using CsvHelper;
using ICSharpCode.SharpZipLib.Zip;
using TaxVision.Customer.Application.Abstractions;

namespace TaxVision.Customer.Infrastructure.Exports;

/// <summary>CP-08 (D-45): CSV (UTF-8 con BOM) dentro de un ZIP cifrado con AES-256; lo abren 7-Zip y WinZip.</summary>
public sealed class AesZipCsvArchive : IProtectedCsvArchive
{
    public byte[] Write(
        string csvFileName,
        IReadOnlyList<string> headers,
        IReadOnlyList<IReadOnlyList<string?>> rows,
        string password
    )
    {
        using var buffer = new MemoryStream();
        using (var zip = new ZipOutputStream(buffer) { IsStreamOwner = false, Password = password })
        {
            zip.PutNextEntry(new ZipEntry(csvFileName) { AESKeySize = 256, DateTime = DateTime.UtcNow });
            using (
                var writer = new StreamWriter(
                    zip,
                    new UTF8Encoding(encoderShouldEmitUTF8Identifier: true),
                    leaveOpen: true
                )
            )
            using (var csv = new CsvWriter(writer, CultureInfo.InvariantCulture))
            {
                WriteRecord(csv, headers);
                foreach (var row in rows)
                    WriteRecord(csv, row);
            }
            zip.CloseEntry();
        }
        return buffer.ToArray();
    }

    private static void WriteRecord(CsvWriter csv, IEnumerable<string?> cells)
    {
        foreach (var cell in cells)
            csv.WriteField(cell);
        csv.NextRecord();
    }
}
