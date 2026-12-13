using BuildingBlocks.ActorTypeAuthorization;
using BuildingBlocks.Web.ActorTypeAuthorization;
using TaxVision.Sms.Api.Controllers;
using Xunit;

namespace TaxVision.Sms.Tests.Api;

/// <summary>CP-08 (D-45): la oficina cerrada o bloqueada exporta los SMS desde la pantalla de bloqueo.</summary>
public sealed class SmsOfficeExportTests
{
    private const string Route = "/sms/exports/messages";

    [Fact]
    public void Export_is_in_the_inventory_and_declared_by_the_service()
    {
        Assert.Contains(("POST", Route), ClosedTenantExportAccess.AllowedRoutes);
        Assert.Equal(
            ClosedTenantExportAccess.AllowedRoutes.Where(route => route.Path.StartsWith("/sms/")).Order(),
            ClosedTenantExportRoutes.Declared(typeof(MessagesController).Assembly).Order()
        );
    }

    [Fact]
    public void Program_registers_the_second_barrier() =>
        Assert.Contains(
            "ClosedTenantExportFilter",
            File.ReadAllText(RepoFile("src", "Services", "Sms", "TaxVision.Sms.Api", "Program.cs")),
            StringComparison.Ordinal
        );

    private static string RepoFile(params string[] parts)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "TaxVision.slnx")))
            dir = dir.Parent;
        Assert.NotNull(dir);
        return Path.Combine([dir!.FullName, .. parts]);
    }
}
