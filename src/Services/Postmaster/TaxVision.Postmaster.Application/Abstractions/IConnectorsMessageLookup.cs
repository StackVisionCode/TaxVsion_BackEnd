namespace TaxVision.Postmaster.Application.Abstractions;

/// <summary>
/// Pregunta a Connectors si un envío por el buzón salió, por su Message-ID (SCR-PC). Solo servicios:
/// <c>POST /connectors/accounts/{accountId}/messages/lookup</c>.
/// </summary>
public interface IConnectorsMessageLookup
{
    Task<MessageLookupOutcome> LookupAsync(
        Guid tenantId,
        Guid accountId,
        string internetMessageId,
        CancellationToken ct
    );
}
