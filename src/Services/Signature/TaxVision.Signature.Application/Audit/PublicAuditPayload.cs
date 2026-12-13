using System.Text.Json;
using System.Text.Json.Nodes;

namespace TaxVision.Signature.Application.Audit;

/// <summary>
/// SP-05: lo que ve un firmante en la verificación pública del acta. La cadena se verifica en el servidor
/// con el contenido completo; aquí solo se muestra lo que sirve para entenderla. Se quitan la IP, el
/// navegador y los motivos (de rechazo, de bloqueo, de fallos) y el PTIN/EFIN queda con los últimos 4.
/// </summary>
public static class PublicAuditPayload
{
    private const string Masked = "••••";

    public static string Redact(string payloadJson)
    {
        JsonNode? root;
        try
        {
            root = JsonNode.Parse(payloadJson);
        }
        catch (JsonException)
        {
            return "{}";
        }

        if (root is not JsonObject obj)
            return "{}";
        RedactObject(obj);
        return obj.ToJsonString();
    }

    private static void RedactObject(JsonObject obj)
    {
        foreach (var name in obj.Select(p => p.Key).ToList())
        {
            if (IsHidden(name))
            {
                obj.Remove(name);
                continue;
            }
            if (IsTaxId(name))
            {
                obj[name] = MaskTaxId(obj[name]);
                continue;
            }
            if (obj[name] is JsonObject child)
                RedactObject(child);
        }
    }

    private static bool IsHidden(string name) =>
        name.EndsWith("Ip", StringComparison.Ordinal)
        || name.Equals("ip", StringComparison.OrdinalIgnoreCase)
        || name.Contains("IpAddress", StringComparison.OrdinalIgnoreCase)
        || name.Contains("UserAgent", StringComparison.OrdinalIgnoreCase)
        || name.Contains("Reason", StringComparison.OrdinalIgnoreCase);

    private static bool IsTaxId(string name) =>
        name.Contains("Ptin", StringComparison.OrdinalIgnoreCase)
        || name.Contains("Efin", StringComparison.OrdinalIgnoreCase);

    private static JsonNode? MaskTaxId(JsonNode? value)
    {
        var text = value?.GetValueKind() == JsonValueKind.String ? value.GetValue<string>() : null;
        if (string.IsNullOrEmpty(text))
            return value?.DeepClone();
        return JsonValue.Create(text.Length <= 4 ? Masked : Masked + text[^4..]);
    }
}
