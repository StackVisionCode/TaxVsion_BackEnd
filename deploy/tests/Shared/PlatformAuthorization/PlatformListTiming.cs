using System.Diagnostics;
using System.Globalization;

namespace TaxVision.Testing.PlatformAuthorization;

/// <summary>
/// V2-F9-L02 (PA-F10-03): tiempo de un listado de la consola con datos sintéticos. Una vuelta de calentamiento y la
/// mediana de cinco; con <c>PLATFORM_PERF_REPORT_DIR</c> deja una línea CSV por medición para la revisión.
/// </summary>
public static class PlatformListTiming
{
    public static async Task<double> MedianAsync(string service, string listing, string scenario, Func<Task> run)
    {
        const int runs = 5;
        await run();
        var samples = new List<double>(runs);
        for (var i = 0; i < runs; i++)
        {
            var watch = Stopwatch.StartNew();
            await run();
            samples.Add(watch.Elapsed.TotalMilliseconds);
        }

        samples.Sort();
        var median = samples[runs / 2];
        var dir = Environment.GetEnvironmentVariable("PLATFORM_PERF_REPORT_DIR");
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
            await File.AppendAllTextAsync(
                Path.Combine(dir, "platform-performance.csv"),
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"{service};{listing};{scenario};{median:F1};{samples[^1]:F1}{Environment.NewLine}"
                )
            );
        }

        return median;
    }
}
