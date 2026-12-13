using System.Text.Json;
using Xunit;

namespace TaxVision.Gateway.Tests.Routing;

// F3-03 (SP-22): el feed .ics anónimo tiene su propia ruta, solo lectura y sin cuerpo; no cuelga de la ruta genérica.
public sealed class CalendarFeedRouteTests
{
    [Fact]
    public void The_ics_feed_has_its_own_read_only_route_ahead_of_the_generic_one()
    {
        var routes = Settings().GetProperty("ReverseProxy").GetProperty("Routes");

        Assert.True(routes.TryGetProperty("calendar-feed", out var feed));
        Assert.Equal("calendar", feed.GetProperty("ClusterId").GetString());
        Assert.Equal("/calendar/feed/{userId}/{token}", feed.GetProperty("Match").GetProperty("Path").GetString());
        Assert.Equal(
            ["GET", "HEAD"],
            feed.GetProperty("Match").GetProperty("Methods").EnumerateArray().Select(m => m.GetString()).ToArray()
        );
        Assert.Equal(0, feed.GetProperty("MaxRequestBodySize").GetInt64());
        Assert.True(feed.GetProperty("Order").GetInt32() < 0);
    }

    private static JsonElement Settings()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "TaxVision.slnx")))
            dir = dir.Parent;
        Assert.NotNull(dir);
        var path = Path.Combine(dir!.FullName, "src", "Gateway", "TaxVision.Gateway", "appsettings.json");
        return JsonDocument.Parse(File.ReadAllText(path)).RootElement;
    }
}
