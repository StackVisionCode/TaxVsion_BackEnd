using TaxVision.Sms.Application.Providers;

namespace TaxVision.Sms.Infrastructure.Providers;

/// <summary>CA-05 (D-88): remitente de cada envío y si una respuesta llegó al número de códigos.</summary>
public static class SmsCodeLineNumbers
{
    /// <summary>El remitente que pide el envío (número de códigos) o, sin él, el del proveedor.</summary>
    public static string? SenderFor(SmsProviderConfig config, SmsSendRequest request) =>
        string.IsNullOrWhiteSpace(request.SenderId) ? config.SenderId : request.SenderId;

    /// <summary>Compara solo los dígitos: el proveedor puede mandar el número con o sin "+".</summary>
    public static bool IsCodeLine(SmsProviderConfig config, string? to)
    {
        var codes = Digits(config.CodesSenderId);
        return codes.Length > 0 && codes == Digits(to);
    }

    private static string Digits(string? value) => new((value ?? string.Empty).Where(char.IsDigit).ToArray());
}
