using BuildingBlocks.Results;
using Microsoft.Extensions.Options;
using TaxVision.Auth.Application.Abstractions;
using TaxVision.Auth.Domain.Platform;

namespace TaxVision.Auth.Application.Platform.Attestations;

/// <summary>
/// V2-F3-L02: quien pide o aprueba una concesión de emergencia firmó la versión vigente del aviso declarando que
/// trabaja desde EE. UU. Igual que la emisión (L06): con la bandera apagada o sin versión publicada no se pide nada.
/// </summary>
public sealed class OperatorAttestationCheck(
    IOptions<PlatformAttestationOptions> options,
    IOperatorNoticeRepository notices,
    IOperatorAttestationRepository attestations
)
{
    public async Task<Result> EnsureSignedInUnitedStatesAsync(Guid userId, CancellationToken ct)
    {
        if (!options.Value.Enabled)
            return Result.Success();
        var current = await notices.GetCurrentAsync(ct);
        if (current is null)
            return Result.Success();

        var signed = await attestations.FindAsync(userId, current.Id, ct);
        if (signed is null)
            return Result.Failure(AttestationErrors.Required);
        return signed.LocatedInUnitedStates ? Result.Success() : Result.Failure(AttestationErrors.OutsideUnitedStates);
    }
}
