using System.Runtime.CompilerServices;
using Microsoft.Extensions.Configuration;
using TaxVision.Notification.Application.PlatformOps;

namespace TaxVision.Notification.Tests.PlatformOps;

/// <summary>Los avisos de operación salen por correo en producción, no desde el equipo de un desarrollador.</summary>
public sealed class PlatformOpsAlertSettingsTests
{
    [Fact]
    public void Development_does_not_email_ops_alerts() =>
        Assert.False(Load("appsettings.json", "appsettings.Development.json").Enabled);

    [Fact]
    public void Production_keeps_ops_alerts_on() => Assert.True(Load("appsettings.json").Enabled);

    private static PlatformOpsAlertOptions Load(params string[] files)
    {
        var builder = new ConfigurationBuilder().SetBasePath(ApiFolder());
        foreach (var file in files)
            builder.AddJsonFile(file, optional: false);
        return builder.Build().GetSection(PlatformOpsAlertOptions.SectionName).Get<PlatformOpsAlertOptions>()!;
    }

    private static string ApiFolder([CallerFilePath] string here = "") =>
        Path.GetFullPath(
            Path.Combine(
                Path.GetDirectoryName(here)!,
                "../../../../src/Services/Notification/TaxVision.Notification.Api"
            )
        );
}
