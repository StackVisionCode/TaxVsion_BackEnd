namespace TaxVision.Sms.Domain.Messages;

/// <summary>
/// Segmentos que cobra el proveedor: si todo cabe en GSM-7 son 160 septetos (153 por parte en multiparte; los de la
/// tabla de escape cuentan doble); si no, UCS-2 con 70 unidades UTF-16 (67 por parte).
/// </summary>
public static class SmsSegments
{
    private const string Basic =
        "@£$¥èéùìòÇ\nØø\rÅåΔ_ΦΓΛΩΠΨΣΘΞÆæßÉ !\"#¤%&'()*+,-./0123456789:;<=>?"
        + "¡ABCDEFGHIJKLMNOPQRSTUVWXYZÄÖÑÜ§¿abcdefghijklmnopqrstuvwxyzäöñüà";

    private const string Extension = "^{}\\[~]|€\f";

    public static int Count(string body)
    {
        if (string.IsNullOrEmpty(body))
            return 1;

        var septets = 0;
        foreach (var c in body)
        {
            if (Basic.Contains(c))
                septets += 1;
            else if (Extension.Contains(c))
                septets += 2;
            else
                return Parts(body.Length, 70, 67);
        }
        return Parts(septets, 160, 153);
    }

    private static int Parts(int units, int single, int multi) => units <= single ? 1 : (units + multi - 1) / multi;
}
