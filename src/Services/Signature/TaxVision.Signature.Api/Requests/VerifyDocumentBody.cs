namespace TaxVision.Signature.Api.Requests;

/// <summary>Cuerpo de POST /signature/verify: el SHA-256 del PDF, calculado en el navegador (64 hex).</summary>
public sealed record VerifyDocumentBody(string Sha256);
