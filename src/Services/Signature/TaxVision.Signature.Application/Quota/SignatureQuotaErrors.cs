using BuildingBlocks.Results;

namespace TaxVision.Signature.Application.Quota;

public static class SignatureQuotaErrors
{
    public const string ExceededCode = "Signature.Quota.Exceeded";

    /// <summary>Sin solicitudes en el período: el CRM arma el texto con <c>remaining</c>, <c>limit</c> y el reinicio.</summary>
    public static Error Exceeded(long remaining, long? limit, DateTime? periodEndUtc) =>
        new Error(
            ExceededCode,
            "Your office has no signature requests left this period. Save it as a draft and send it when the period resets."
        ).WithParams(("remaining", remaining), ("limit", limit), ("periodEndUtc", periodEndUtc));
}
