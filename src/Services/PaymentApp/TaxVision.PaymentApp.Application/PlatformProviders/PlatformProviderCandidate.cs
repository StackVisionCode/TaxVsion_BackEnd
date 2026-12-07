using BuildingBlocks.Results;
using TaxVision.PaymentApp.Application.Abstractions.Payments;
using TaxVision.PaymentApp.Domain.PlatformProviders;

namespace TaxVision.PaymentApp.Application.PlatformProviders;

/// <summary>Prueba con el proveedor exactamente lo que quedaría guardado: lo que ya había más lo nuevo.</summary>
internal static class PlatformProviderCandidate
{
    public static async Task<Result> VerifyAsync(
        PlatformPaymentProviderDefinition definition,
        PlatformPaymentProvider? existing,
        PlatformProviderChange change,
        IPlatformProviderSecretCipher cipher,
        IPlatformProviderConnectionTester tester,
        CancellationToken ct
    )
    {
        if (change.Values.Count == 0)
            return Result.Success();

        var candidate = new Dictionary<string, string>(change.Values, StringComparer.Ordinal);
        foreach (var field in definition.Fields)
        {
            if (candidate.ContainsKey(field.Name) || existing?.Field(field.Name) is not { } stored)
                continue;

            if (!stored.IsSecret)
                candidate[field.Name] = stored.Value;
            else if (cipher.TryUnprotect(stored.Value, out var plain))
                candidate[field.Name] = plain;
            else
                return Result.Failure(PlatformProviderErrors.FieldRequired(field.Name)); // cambió la llave: escribirlo de nuevo
        }

        var check = await tester.TestAsync(definition.Code, candidate, ct);
        return check.Outcome switch
        {
            PlatformProviderConnectionOutcome.Rejected => Result.Failure(
                PlatformPaymentProviderAdminErrors.CredentialsRejected(check.RejectedField)
            ),
            PlatformProviderConnectionOutcome.Unreachable => Result.Failure(
                PlatformPaymentProviderAdminErrors.ProviderUnreachable
            ),
            _ => Result.Success(),
        };
    }
}
