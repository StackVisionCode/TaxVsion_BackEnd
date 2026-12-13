using BuildingBlocks.ActorTypeAuthorization;
using BuildingBlocks.Web.ActorTypeAuthorization;
using TaxVision.Calendar.Api.Controllers;
using Xunit;

namespace TaxVision.Calendar.Tests.Api;

/// <summary>CP-08 (D-45): la oficina cerrada o bloqueada exporta las citas desde la pantalla de bloqueo.</summary>
public sealed class CalendarOfficeExportTests
{
    private const string Route = "/calendar/exports/appointments";

    [Fact]
    public void Export_is_in_the_inventory_and_declared_by_the_service()
    {
        Assert.Contains(("POST", Route), ClosedTenantExportAccess.AllowedRoutes);
        Assert.Equal(
            ClosedTenantExportAccess.AllowedRoutes.Where(route => route.Path.StartsWith("/calendar/")).Order(),
            ClosedTenantExportRoutes.Declared(typeof(AppointmentsController).Assembly).Order()
        );
    }

    [Fact]
    public void Program_registers_the_second_barrier() =>
        Assert.Contains(
            "AddClosedTenantExportAccess(",
            File.ReadAllText(RepoFile("src", "Services", "Calendar", "TaxVision.Calendar.Api", "Program.cs")),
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
