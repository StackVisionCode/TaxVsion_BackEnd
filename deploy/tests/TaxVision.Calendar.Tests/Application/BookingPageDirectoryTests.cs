using System.Text.Json;
using TaxVision.Calendar.Application.PublicBookings.Platform;
using Xunit;

namespace TaxVision.Calendar.Tests.Application;

/// <summary>
/// Quien solo lee o gestiona reservas elige la página y el anfitrión sin ver su configuración: id, título, si está
/// activa y los anfitriones con su nombre. Sin correos, enlaces de reunión ni nada del visitante.
/// </summary>
public sealed class BookingPageDirectoryTests
{
    private readonly DemoHostKit _kit = new();

    [Fact]
    public async Task Lists_pages_with_host_names_only()
    {
        var page = _kit.ActivePage(_kit.Ana, _kit.Ben);
        await _kit.ConfirmAsync(_kit.Ana, (await _kit.SlotsAsync())[0], "jane@acme-tax.com");

        var directory = await ListBookingPageDirectoryHandler.Handle(
            new ListBookingPageDirectoryQuery(DemoHostKit.Tenant),
            _kit.Store,
            default
        );

        Assert.True(directory.IsSuccess);
        var item = Assert.Single(directory.Value);
        Assert.Equal((page.Id, page.Title.En, true), (item.Id, item.Title, item.IsActive));
        Assert.Equal([_kit.Ana, _kit.Ben], item.Hosts.Select(h => h.UserId));
        var json = JsonSerializer.Serialize(directory.Value);
        Assert.DoesNotContain("@", json);
        Assert.DoesNotContain("zoom", json);
        Assert.DoesNotContain("Email", json);
    }
}
