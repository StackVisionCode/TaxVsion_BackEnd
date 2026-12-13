using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using BuildingBlocks.Infrastructure.Security;
using Microsoft.Extensions.Logging;
using TaxVision.Sms.Application.Messages.Abstractions;

namespace TaxVision.Sms.Infrastructure.Wallet;

public sealed class WalletServiceOptions
{
    public const string SectionName = "WalletService";

    /// <summary>Base URL del servicio Wallet. En Docker: http://wallet-api:8080.</summary>
    public string BaseUrl { get; set; } = "http://localhost:5270";
}

/// <summary>
/// Cliente del PEP del Wallet para el cobro de SMS individuales (00_Plan §5). El Wallet es independiente;
/// SMS lo usa con <c>referenceType="individual-sms"</c>. Endpoints internos (no por el Gateway):
/// reservar (<c>POST /internal/wallet/reservations</c>, on-behalf-of el bearer o M2M del tenant; fail-closed)
/// y liquidar (<c>POST /internal/wallet/reservations/settle</c>, M2M; lanza ante fallo transitorio, no-op si 4xx).
/// Copia del cliente de Campaigns.
/// </summary>
public sealed class WalletSpendClient(
    HttpClient http,
    IServiceTokenAcquirer tokenAcquirer,
    ILogger<WalletSpendClient> logger
) : IWalletSpendClient
{
    public async Task<WalletReserveResult> ReserveAsync(
        Guid tenantId,
        string referenceType,
        Guid referenceId,
        WalletUnitCounts units,
        string? callerBearerToken,
        string? description = null,
        Guid? requestedByUserId = null,
        CancellationToken ct = default
    )
    {
        var token = callerBearerToken;
        if (string.IsNullOrWhiteSpace(token))
            token = await tokenAcquirer.GetTokenAsync(tenantId, ct); // sin sesión humana (M2M del tenant)
        if (string.IsNullOrWhiteSpace(token))
        {
            logger.LogWarning(
                "No credential to reserve funds for {RefType}:{RefId} (tenant {TenantId}).",
                referenceType,
                referenceId,
                tenantId
            );
            return WalletReserveResult.Unreachable();
        }

        var payload = new ReservePayload(
            referenceType,
            referenceId,
            units.Email,
            units.Sms,
            units.Push,
            units.WhatsApp,
            Cut(description),
            requestedByUserId
        );
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, "internal/wallet/reservations")
            {
                Content = JsonContent.Create(payload),
            };
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);

            using var response = await http.SendAsync(request, ct);
            if (!response.IsSuccessStatusCode)
            {
                logger.LogWarning(
                    "Wallet reserve returned {Status} for {RefType}:{RefId} (tenant {TenantId}); blocking send.",
                    (int)response.StatusCode,
                    referenceType,
                    referenceId,
                    tenantId
                );
                return WalletReserveResult.Unreachable();
            }

            var dto = await response.Content.ReadFromJsonAsync<ReserveResponse>(ct);
            if (dto is null)
                return WalletReserveResult.Unreachable();

            return new WalletReserveResult(
                true,
                dto.Authorized,
                dto.CostMicros,
                dto.AvailableMicros,
                dto.DeficitMicros,
                dto.Currency ?? "USD",
                dto.Frozen
            );
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            logger.LogWarning(
                ex,
                "Could not reach Wallet to reserve for {RefType}:{RefId} (tenant {TenantId}).",
                referenceType,
                referenceId,
                tenantId
            );
            return WalletReserveResult.Unreachable();
        }
    }

    public async Task SettleAsync(
        Guid tenantId,
        string referenceType,
        Guid referenceId,
        int consumedUnits,
        string? callerBearerToken,
        CancellationToken ct = default
    )
    {
        // Mismo esquema de credencial que reserve: on-behalf-of el bearer del usuario (envío individual en
        // request) y M2M del tenant como fallback (settle diferido / reconciliación sin sesión humana).
        var token = callerBearerToken;
        if (string.IsNullOrWhiteSpace(token))
            token = await tokenAcquirer.GetTokenAsync(tenantId, ct);
        if (string.IsNullOrWhiteSpace(token))
            throw new InvalidOperationException(
                $"No credential to settle {referenceType}:{referenceId} (tenant {tenantId})."
            );

        var payload = new SettlePayload(referenceType, referenceId, consumedUnits);
        using var request = new HttpRequestMessage(HttpMethod.Post, "internal/wallet/reservations/settle")
        {
            Content = JsonContent.Create(payload),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);

        using var response = await http.SendAsync(request, ct);
        if (response.IsSuccessStatusCode)
            return;

        // 4xx (p.ej. referencia sin reserva): terminal, salvo los transitorios.
        if ((int)response.StatusCode is >= 400 and < 500 && !IsTransient(response.StatusCode))
        {
            logger.LogWarning(
                "Wallet settle returned {Status} for {RefType}:{RefId} (tenant {TenantId}); treating as no-op.",
                (int)response.StatusCode,
                referenceType,
                referenceId,
                tenantId
            );
            return;
        }

        // 5xx / transitorios / transporte: se reintenta.
        throw new InvalidOperationException(
            $"Wallet settle failed ({(int)response.StatusCode}) for {referenceType}:{referenceId} (tenant {tenantId})."
        );
    }

    // 401/403: credencial vencida o mal rotada. 408: timeout. 409: choque de concurrencia en el Wallet.
    // Tomarlos por terminales pierde el cobro en silencio.
    private static bool IsTransient(HttpStatusCode status) =>
        status
            is HttpStatusCode.Unauthorized
                or HttpStatusCode.Forbidden
                or HttpStatusCode.RequestTimeout
                or HttpStatusCode.Conflict
                or HttpStatusCode.TooManyRequests;

    // El Wallet acepta hasta 200 caracteres; sin cortar un par sustituto.
    private const int MaxDescriptionLength = 200;

    private static string? Cut(string? description)
    {
        var trimmed = description?.Trim();
        if (string.IsNullOrEmpty(trimmed))
            return null;
        if (trimmed.Length <= MaxDescriptionLength)
            return trimmed;
        var length = char.IsHighSurrogate(trimmed[MaxDescriptionLength - 1])
            ? MaxDescriptionLength - 1
            : MaxDescriptionLength;
        return trimmed[..length];
    }

    // Description y RequestedByUserId son opcionales: un Wallet viejo los ignora.
    private sealed record ReservePayload(
        string ReferenceType,
        Guid ReferenceId,
        long Email,
        long Sms,
        long Push,
        long WhatsApp,
        string? Description,
        Guid? RequestedByUserId
    );

    private sealed record SettlePayload(string ReferenceType, Guid ReferenceId, int ConsumedUnits);

    private sealed record ReserveResponse(
        bool Authorized,
        Guid? ReservationId,
        int PriceBookVersion,
        long CostMicros,
        long AvailableMicros,
        long DeficitMicros,
        string? Currency,
        bool Frozen = false
    );
}
