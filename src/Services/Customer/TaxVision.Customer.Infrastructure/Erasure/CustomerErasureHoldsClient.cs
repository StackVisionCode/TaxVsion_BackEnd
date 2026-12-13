using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using BuildingBlocks.Infrastructure.Security;
using BuildingBlocks.Messaging.CustomerIntegrationEvents;
using BuildingBlocks.Results;
using Microsoft.Extensions.Logging;
using TaxVision.Customer.Application.Abstractions;
using TaxVision.Customer.Domain.Customers;

namespace TaxVision.Customer.Infrastructure.Erasure;

public sealed class SignatureClientOptions
{
    public const string SectionName = "SignatureClient";

    /// <summary>Base URL de Signature. En Docker: http://signature-api:8080.</summary>
    public string BaseUrl { get; set; } = "http://localhost:5340";
}

/// <summary>
/// PB-07: pregunta a CloudStorage y a Firmas, con token de servicio de la oficina, si el cliente tiene legal holds y
/// cuándo firmó su última declaración. Token o red caídos devuelven <see cref="CustomerErasureErrors.ChecksUnavailable"/>.
/// </summary>
internal sealed class CustomerErasureHoldsClient(
    IHttpClientFactory httpClients,
    IServiceTokenAcquirer tokenAcquirer,
    ILogger<CustomerErasureHoldsClient> logger
) : ICustomerErasureHoldsClient
{
    public const string CloudStorageClientName = "customer-erasure-cloudstorage";
    public const string SignatureClientName = "customer-erasure-signature";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public Task<Result<CustomerErasureHoldsResponse>> GetFileHoldsAsync(
        Guid tenantId,
        Guid customerId,
        CancellationToken ct
    ) => GetAsync(CloudStorageClientName, tenantId, customerId, ct);

    public Task<Result<CustomerErasureHoldsResponse>> GetSignatureHoldsAsync(
        Guid tenantId,
        Guid customerId,
        CancellationToken ct
    ) => GetAsync(SignatureClientName, tenantId, customerId, ct);

    private async Task<Result<CustomerErasureHoldsResponse>> GetAsync(
        string clientName,
        Guid tenantId,
        Guid customerId,
        CancellationToken ct
    )
    {
        try
        {
            var token = await tokenAcquirer.GetTokenAsync(tenantId, ct);
            if (string.IsNullOrEmpty(token))
                return Result.Failure<CustomerErasureHoldsResponse>(CustomerErasureErrors.ChecksUnavailable);

            var http = httpClients.CreateClient(clientName);
            using var request = new HttpRequestMessage(
                HttpMethod.Get,
                $"internal/customer-erasure/customers/{customerId}/holds"
            );
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            using var response = await http.SendAsync(request, ct);
            if (!response.IsSuccessStatusCode)
            {
                logger.LogWarning(
                    "Erasure holds check {Client} failed ({Status}).",
                    clientName,
                    (int)response.StatusCode
                );
                return Result.Failure<CustomerErasureHoldsResponse>(CustomerErasureErrors.ChecksUnavailable);
            }

            var body = await response.Content.ReadFromJsonAsync<CustomerErasureHoldsResponse>(Json, ct);
            return body is null
                ? Result.Failure<CustomerErasureHoldsResponse>(CustomerErasureErrors.ChecksUnavailable)
                : Result.Success(body);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
        {
            logger.LogWarning(ex, "Erasure holds check {Client} is unreachable.", clientName);
            return Result.Failure<CustomerErasureHoldsResponse>(CustomerErasureErrors.ChecksUnavailable);
        }
    }
}
