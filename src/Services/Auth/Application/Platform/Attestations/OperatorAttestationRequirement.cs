using Microsoft.Extensions.Options;
using TaxVision.Auth.Application.Abstractions;
using TaxVision.Auth.Domain.Users;

namespace TaxVision.Auth.Application.Platform.Attestations;

/// <summary>Bandera del aviso firmado por cada operador (DV2-22). Apagada, ninguna emisión cambia.</summary>
public sealed class PlatformAttestationOptions
{
    public const string SectionName = "PlatformAttestation";

    public bool Enabled { get; set; }
}

/// <summary>Decide si la emisión de un usuario debe salir con el token «solo aviso».</summary>
public interface IOperatorAttestationRequirement
{
    Task<bool> MustSignAsync(User user, CancellationToken ct);
}

/// <summary>
/// Solo operadores de plataforma, con la bandera encendida y una versión publicada que todavía no firmaron. Sin
/// versión publicada no hay marca.
/// </summary>
public sealed class OperatorAttestationRequirement(
    IOptions<PlatformAttestationOptions> options,
    IOperatorNoticeRepository notices,
    IOperatorAttestationRepository attestations
) : IOperatorAttestationRequirement
{
    public async Task<bool> MustSignAsync(User user, CancellationToken ct)
    {
        if (!options.Value.Enabled || user.ActorType != UserActorType.PlatformAdmin)
            return false;
        var current = await notices.GetCurrentAsync(ct);
        return current is not null && !await attestations.ExistsAsync(user.Id, current.Id, ct);
    }
}
