using System.Reflection;
using Microsoft.Extensions.Options;
using TaxVision.Mobile.Application.Vehicles;
using Wolverine;

namespace TaxVision.Mobile.Tests;

/// <summary>Opciones de la foto del vehículo para llamar a los handlers sin host.</summary>
internal static class TestVehicleOptions
{
    public static IOptions<VehiclePhotoOptions> Default => Options.Create(new VehiclePhotoOptions());

    public static IOptions<VehiclePhotoOptions> With(bool acceptLegacyReference = true, int maxVehicles = 10) =>
        Options.Create(
            new VehiclePhotoOptions
            {
                AcceptLegacyReference = acceptLegacyReference,
                MaxVehiclesPerCustomer = maxVehicles,
            }
        );
}

/// <summary>IMessageBus que solo anota lo publicado. Cualquier otra llamada es un error de la prueba.</summary>
public class RecordingBus : DispatchProxy
{
    public List<object> Published { get; } = [];

    /// <summary>Se llama al publicar, antes de anotar: sirve para comprobar qué ya estaba guardado.</summary>
    public Action<object>? OnPublish { get; set; }

    public static (IMessageBus Bus, RecordingBus Recorder) Create()
    {
        var bus = DispatchProxy.Create<IMessageBus, RecordingBus>();
        return (bus, (RecordingBus)(object)bus);
    }

    protected override object? Invoke(MethodInfo? method, object?[]? args)
    {
        if (method?.Name != nameof(IMessageBus.PublishAsync))
            throw new NotSupportedException($"Unexpected bus call: {method?.Name}");
        OnPublish?.Invoke(args![0]!);
        Published.Add(args![0]!);
        return ValueTask.CompletedTask;
    }
}
