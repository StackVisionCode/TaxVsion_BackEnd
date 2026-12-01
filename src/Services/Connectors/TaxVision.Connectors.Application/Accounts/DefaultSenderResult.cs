namespace TaxVision.Connectors.Application.Accounts;

/// <summary>El buzón que quedó como buzón de envío de la oficina.</summary>
public sealed record DefaultSenderResult(Guid AccountId, string EmailAddress);
