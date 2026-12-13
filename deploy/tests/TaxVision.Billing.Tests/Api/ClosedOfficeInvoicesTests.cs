using System.Reflection;
using BuildingBlocks.ActorTypeAuthorization;
using BuildingBlocks.Web.ActorTypeAuthorization;
using TaxVision.Billing.Api.Controllers;
using Xunit;

namespace TaxVision.Billing.Tests.Api;

/// <summary>Oficina cerrada: el cliente del portal solo lista sus facturas cobradas; el resto de Billing sigue cerrado.</summary>
public sealed class ClosedOfficeInvoicesTests
{
    [Fact]
    public void Only_the_closed_list_accepts_the_portal_mark() =>
        Assert.Equal(
            ClosedOfficePortalAccess.AllowedRoutes.Where(route => route.Path.StartsWith("/billing/")).Order(),
            ClosedOfficePortalRoutes.Declared(typeof(InvoicesController).Assembly).Order()
        );

    [Fact]
    public void It_is_the_only_controller_open_to_portal_clients()
    {
        var open = typeof(InvoicesController)
            .Assembly.GetTypes()
            .Where(type =>
                type.GetCustomAttribute<AllowActorTypesAttribute>()?.ActorTypes.Contains(ActorType.CustomerPortal)
                == true
            );

        Assert.Equal([typeof(ClosedOfficeInvoicesController)], open);
    }

    [Fact]
    public void Program_registers_the_portal_barrier() =>
        Assert.Contains(
            "new BuildingBlocks.Web.ActorTypeAuthorization.ClosedOfficePortalFilter()",
            File.ReadAllText(RepoFile("src", "Services", "Billing", "TaxVision.Billing.Api", "Program.cs")),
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
