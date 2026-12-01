namespace TaxVision.Connectors.Application.Messages;

/// <summary>M2M — <c>POST /connectors/accounts/{accountId}/messages/lookup</c>: ¿salió este Message-ID por el buzón?</summary>
public sealed record LookupSentMessageQuery(Guid TenantId, Guid AccountId, string InternetMessageId);
