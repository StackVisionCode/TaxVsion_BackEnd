using System.Text.Json;
using Xunit;

namespace TaxVision.Gateway.Tests.Pipeline;

/// <summary>
/// La foto del vehículo viaja como multipart de hasta 8 MB: solo su ruta sube el tope del cuerpo (~9 MiB). El resto
/// de /mobile se queda en 16 KB.
/// </summary>
public sealed class GatewayVehiclePhotoRouteTests
{
    [Fact]
    public void Only_the_vehicle_photo_upload_gets_the_larger_body()
    {
        var routes = Settings().GetProperty("ReverseProxy").GetProperty("Routes");

        var photo = routes.GetProperty("mobile-vehicle-photo");
        Assert.Equal("mobile", photo.GetProperty("ClusterId").GetString());
        Assert.Equal(-10, photo.GetProperty("Order").GetInt32());
        Assert.Equal(9 * 1024 * 1024, photo.GetProperty("MaxRequestBodySize").GetInt64());
        Assert.Equal("/mobile/vehicles/{id}/photo", photo.GetProperty("Match").GetProperty("Path").GetString());
        Assert.Equal(
            ["POST"],
            photo.GetProperty("Match").GetProperty("Methods").EnumerateArray().Select(m => m.GetString())
        );
        Assert.Equal(16384, routes.GetProperty("mobile").GetProperty("MaxRequestBodySize").GetInt64());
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
