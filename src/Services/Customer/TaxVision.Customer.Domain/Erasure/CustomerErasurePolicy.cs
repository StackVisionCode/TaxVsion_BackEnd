using System.Globalization;

namespace TaxVision.Customer.Domain.Erasure;

/// <summary>Motivo por el que todavía no se puede borrar un cliente. <c>AvailableOnUtc</c> null = sin fecha.</summary>
public sealed record CustomerErasureBlocker(string Code, string Reason, DateTime? AvailableOnUtc);

/// <summary>
/// PB-07: "Delete client" se bloquea si hay una declaración firmada dentro del plazo de IRC §6107 (años de
/// <c>PrivacySettings</c>, 3 por defecto) o un legal hold en CloudStorage o en Firmas.
/// </summary>
public static class CustomerErasurePolicy
{
    public const string ReturnRetentionCode = "Customer.Erasure.ReturnRetention";
    public const string FileLegalHoldCode = "Customer.Erasure.FileLegalHold";
    public const string SignatureLegalHoldCode = "Customer.Erasure.SignatureLegalHold";

    public static IReadOnlyList<CustomerErasureBlocker> Evaluate(
        int fileLegalHolds,
        int signatureLegalHolds,
        DateTime? lastReturnSignedAtUtc,
        int returnRetentionYears,
        DateTime nowUtc
    )
    {
        var blockers = new List<CustomerErasureBlocker>();

        if (lastReturnSignedAtUtc is { } signedAt)
        {
            var availableOn = signedAt.AddYears(Math.Max(returnRetentionYears, 0));
            if (availableOn > nowUtc)
                blockers.Add(
                    new CustomerErasureBlocker(
                        ReturnRetentionCode,
                        $"A tax return for this client was signed on {Day(signedAt)}. IRC §6107 requires keeping "
                            + $"it for {returnRetentionYears} years, so the client can be deleted on {Day(availableOn)}.",
                        availableOn
                    )
                );
        }

        if (fileLegalHolds > 0)
            blockers.Add(
                new CustomerErasureBlocker(
                    FileLegalHoldCode,
                    $"{Count(fileLegalHolds, "file is", "files are")} under legal hold. Lift the hold in Documents first.",
                    null
                )
            );

        if (signatureLegalHolds > 0)
            blockers.Add(
                new CustomerErasureBlocker(
                    SignatureLegalHoldCode,
                    $"{Count(signatureLegalHolds, "signature request is", "signature requests are")} under legal hold. "
                        + "Lift the hold in E-Signatures first.",
                    null
                )
            );

        return blockers;
    }

    private static string Day(DateTime value) => value.ToString("MMM d, yyyy", CultureInfo.InvariantCulture);

    private static string Count(int count, string one, string many) =>
        count == 1 ? $"1 {one}" : $"{count.ToString(CultureInfo.InvariantCulture)} {many}";
}
