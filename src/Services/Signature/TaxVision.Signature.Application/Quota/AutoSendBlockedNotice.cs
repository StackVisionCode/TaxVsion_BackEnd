using System.Security.Cryptography;
using System.Text;
using BuildingBlocks.Messaging.SignatureIntegrationEvents;
using BuildingBlocks.Results;
using TaxVision.Signature.Domain.Requests;

namespace TaxVision.Signature.Application.Quota;

/// <summary>
/// Envío automático desde un formulario denegado por cuota: la solicitud queda sin enviar y se avisa a la oficina.
/// El <c>EventId</c> es un UUID v5 de la solicitud, así un reintento del mismo envío no repite el aviso.
/// </summary>
public static class AutoSendBlockedNotice
{
    private static readonly Guid NoticeNamespace = Guid.Parse("6f1c2a8e-3b7d-4e19-9c55-2d8a4b7e1f03");

    /// <summary>Null si no aplica: un envío manual, otro error o un programado (nunca se deniega).</summary>
    public static SignatureAutoSendBlockedByQuotaIntegrationEvent? For(
        SignatureRequest request,
        bool manual,
        Error error,
        string? correlationId
    )
    {
        if (manual || error.Code != SignatureQuotaErrors.ExceededCode)
            return null;

        return new SignatureAutoSendBlockedByQuotaIntegrationEvent
        {
            EventId = NoticeId(request.TenantId, request.Id),
            TenantId = request.TenantId,
            CorrelationId = correlationId ?? string.Empty,
            SignatureRequestId = request.Id,
            Title = request.Title,
            Limit = Param(error, "limit") is long limit ? limit : null,
            PeriodEndUtc = Param(error, "periodEndUtc") is DateTime end ? end : null,
        };
    }

    private static object? Param(Error error, string name) =>
        error.Params is { } values && values.TryGetValue(name, out var value) ? value : null;

    private static Guid NoticeId(Guid tenantId, Guid requestId)
    {
        var name = Encoding.UTF8.GetBytes($"{tenantId:D}|{requestId:D}|auto-send-blocked");
        var input = new byte[16 + name.Length];
        NoticeNamespace.TryWriteBytes(input, bigEndian: true, out _);
        name.CopyTo(input, 16);

        var hash = SHA1.HashData(input);
        hash[6] = (byte)((hash[6] & 0x0F) | 0x50);
        hash[8] = (byte)((hash[8] & 0x3F) | 0x80);
        return new Guid(hash.AsSpan(0, 16), bigEndian: true);
    }
}
