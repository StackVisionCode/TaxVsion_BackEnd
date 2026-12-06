using System.Diagnostics;
using System.Security.Cryptography;
using TaxVision.Signature.Application.Abstractions.Sealing;

namespace TaxVision.Signature.Application.Platform;

/// <summary>Solicitud con el sellado marcado como fallido. Solo metadatos: sin firmantes, títulos ni archivos.</summary>
public sealed record FailedSealItem(
    Guid SignatureRequestId,
    Guid TenantId,
    DateTime SealingFailedAtUtc,
    DateTime? CompletedAtUtc,
    int DocumentCount,
    int UnsealedDocumentCount
);

public sealed record FailedSealTenantCount(Guid TenantId, int Count);

/// <summary>Sellados fallidos cross-tenant: total, conteo por oficina y los más recientes.</summary>
public sealed record FailedSealsResponse(
    int Total,
    IReadOnlyList<FailedSealTenantCount> ByTenant,
    IReadOnlyList<FailedSealItem> Items
);

/// <summary>Sin <c>TenantId</c>, todas las oficinas.</summary>
public sealed record ListFailedSealsQuery(Guid? TenantId = null, int Take = 100)
{
    public const int MaxTake = 500;
}

/// <summary>Lectura cross-tenant de los sellados fallidos (consulta de plataforma).</summary>
public interface IFailedSealsReader
{
    Task<FailedSealsResponse> ListAsync(Guid? tenantId, int take, CancellationToken ct);
}

public static class ListFailedSealsHandler
{
    public static Task<FailedSealsResponse> Handle(
        ListFailedSealsQuery query,
        IFailedSealsReader reader,
        CancellationToken ct
    ) => reader.ListAsync(query.TenantId, Math.Clamp(query.Take, 1, ListFailedSealsQuery.MaxTake), ct);
}

/// <summary>Respuesta de la TSA a una prueba en vivo. Solo el código de error, nunca el mensaje de red.</summary>
public sealed record TsaStatus(bool Reachable, long ResponseTimeMs, string? ErrorCode, DateTime CheckedAtUtc);

/// <summary>Certificado con que se sella (datos públicos, los mismos que muestra Adobe).</summary>
public sealed record SealingCertificateStatus(
    bool Configured,
    string? Subject,
    string? Issuer,
    string? SerialNumber,
    DateTime? NotAfterUtc,
    int? DaysUntilExpiry,
    bool Expired
);

public sealed record SealingStatusResponse(TsaStatus Tsa, SealingCertificateStatus Certificate);

public sealed record GetSealingStatusQuery;

public static class GetSealingStatusHandler
{
    public static async Task<SealingStatusResponse> Handle(
        GetSealingStatusQuery query,
        IDocumentSealingEngine sealer,
        ITimestampAuthorityClient tsa,
        TimeProvider clock,
        CancellationToken ct
    )
    {
        var now = clock.GetUtcNow().UtcDateTime;

        // Prueba con un resumen al azar: no sella nada.
        var stopwatch = Stopwatch.StartNew();
        var probe = await tsa.RequestTimestampAsync(RandomNumberGenerator.GetBytes(32), ct);
        stopwatch.Stop();
        var tsaStatus = new TsaStatus(
            probe.IsSuccess,
            stopwatch.ElapsedMilliseconds,
            probe.IsSuccess ? null : probe.Error.Code,
            now
        );

        var seal = sealer.DescribeSealCertificate();
        var certificate = seal is null
            ? new SealingCertificateStatus(false, null, null, null, null, null, false)
            : new SealingCertificateStatus(
                true,
                seal.Subject,
                seal.Issuer,
                seal.SerialNumber,
                seal.NotAfterUtc,
                (int)Math.Floor((seal.NotAfterUtc - now).TotalDays),
                seal.NotAfterUtc <= now
            );

        return new SealingStatusResponse(tsaStatus, certificate);
    }
}
