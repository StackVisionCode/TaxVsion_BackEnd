namespace TaxVision.Postmaster.Application.Sending.Queries.GetSenderStatus;

/// <summary><c>GET /postmaster/sender-status</c>: estado del envío de la oficina del token (tarjeta «Sending»).</summary>
public sealed record GetSenderStatusQuery(Guid TenantId, DateTime NowUtc);
