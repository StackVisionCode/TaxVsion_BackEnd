using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using BuildingBlocks.Infrastructure.Security;
using Microsoft.Extensions.Logging;
using TaxVision.Campaigns.Application.Runs.Abstractions;

namespace TaxVision.Campaigns.Infrastructure.Wallet;

/// <summary>
/// PW-06: <c>POST /internal/wallet/reservations/refund-unit</c> con el M2M del tenant. 204 = devuelto; 409 = el run
/// no se liquidó todavía; 404/422 = nada que devolver. Lo demás lanza para que la cola reintente.
/// </summary>
public sealed class WalletRefundClient(
    HttpClient http,
    IServiceTokenAcquirer tokenAcquirer,
    ILogger<WalletRefundClient> logger
) : IWalletRefundClient
{
    public async Task<WalletRefundOutcome> RefundUnitAsync(
        Guid tenantId,
        string referenceType,
        Guid referenceId,
        Guid unitId,
        DateTime lostAtUtc,
        CancellationToken ct = default
    )
    {
        var token = await tokenAcquirer.GetTokenAsync(tenantId, ct);
        if (string.IsNullOrWhiteSpace(token))
            throw new InvalidOperationException(
                $"No credential to refund {referenceType}:{referenceId} (tenant {tenantId})."
            );

        using var request = new HttpRequestMessage(HttpMethod.Post, "internal/wallet/reservations/refund-unit")
        {
            Content = JsonContent.Create(new RefundPayload(referenceType, referenceId, unitId, lostAtUtc)),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);

        using var response = await http.SendAsync(request, ct);
        switch (response.StatusCode)
        {
            case HttpStatusCode.NoContent or HttpStatusCode.OK:
                return WalletRefundOutcome.Refunded;
            case HttpStatusCode.Conflict:
                return WalletRefundOutcome.NotSettledYet;
            case HttpStatusCode.NotFound or HttpStatusCode.UnprocessableEntity:
                logger.LogInformation(
                    "Wallet had nothing to refund for {RefType}:{RefId} unit {UnitId} (tenant {TenantId}).",
                    referenceType,
                    referenceId,
                    unitId,
                    tenantId
                );
                return WalletRefundOutcome.NotRefundable;
            default:
                throw new InvalidOperationException(
                    $"Wallet refund failed ({(int)response.StatusCode}) for {referenceType}:{referenceId} (tenant {tenantId})."
                );
        }
    }

    private sealed record RefundPayload(string ReferenceType, Guid ReferenceId, Guid UnitId, DateTime LostAtUtc);
}
