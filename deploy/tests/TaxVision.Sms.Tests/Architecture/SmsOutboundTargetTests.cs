using System.Reflection;
using Microsoft.AspNetCore.Mvc;
using TaxVision.Sms.Api.Controllers;

namespace TaxVision.Sms.Tests.Architecture;

/// <summary>
/// SSRF (OWASP API7): la URL base de cada proveedor de SMS y la de los webhooks salen solo de configuración
/// (<c>Sms:Providers:{code}</c>). Ningún cuerpo, query ni ruta de un endpoint de Sms recibe un host, puerto o URL de
/// proveedor que el servicio vaya a llamar. Si un día un operador u oficina puede configurarlos, esta prueba falla y
/// hay que validarlos con <c>OutboundHostGuard</c>.
/// </summary>
public sealed class SmsOutboundTargetTests
{
    private static readonly string[] TargetNames =
    [
        "BaseUrl",
        "Host",
        "Port",
        "Endpoint",
        "SendPath",
        "WebhookUrl",
        "CallbackUrl",
        "PublicWebhookBaseUrl",
    ];

    [Fact]
    public void No_endpoint_accepts_a_provider_host_or_url()
    {
        var offending = typeof(MessagesController)
            .Assembly.GetTypes()
            .Where(t => typeof(ControllerBase).IsAssignableFrom(t))
            .SelectMany(c => c.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly))
            .SelectMany(m => m.GetParameters().Select(p => (Action: $"{m.DeclaringType!.Name}.{m.Name}", p)))
            .SelectMany(x => Names(x.p).Select(name => $"{x.Action}: {name}"))
            .ToList();

        Assert.True(offending.Count == 0, "Parámetros con destino de salida: " + string.Join(", ", offending));
    }

    private static IEnumerable<string> Names(ParameterInfo parameter)
    {
        if (TargetNames.Contains(parameter.Name, StringComparer.OrdinalIgnoreCase))
            yield return parameter.Name!;

        var type = parameter.ParameterType;
        if (type.IsPrimitive || type == typeof(string) || type.Namespace?.StartsWith("System") == true)
            yield break;

        foreach (var property in type.GetProperties())
            if (TargetNames.Contains(property.Name, StringComparer.OrdinalIgnoreCase))
                yield return $"{type.Name}.{property.Name}";
    }
}
