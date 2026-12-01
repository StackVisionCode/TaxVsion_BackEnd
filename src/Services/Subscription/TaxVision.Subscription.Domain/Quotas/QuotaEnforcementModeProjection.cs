using BuildingBlocks.Domain;
using BuildingBlocks.Results;

namespace TaxVision.Subscription.Domain.Quotas;

/// <summary>
/// Inv. 08 F3 (A-9): proyección del modo de cada cupo vendible, una fila por clave, alimentada por el evento que publica
/// el servicio dueño (al cambiar el modo y al arrancar). Sin fila, el modo se desconoce y se trata como <c>Measure</c>:
/// no se publica un add-on de un cupo que nadie confirmó hacer cumplir (D4). Sin oficina: es de toda la plataforma.
/// </summary>
public sealed class QuotaEnforcementModeProjection : BaseEntity
{
    public const int KeyMaxLength = 100;
    public const int OwnerMaxLength = 50;

    private QuotaEnforcementModeProjection() { }

    public string Key { get; private set; } = string.Empty;
    public string OwnerContext { get; private set; } = string.Empty;
    public QuotaEnforcementState Mode { get; private set; }

    /// <summary>Cuándo cambió el modo en el servicio dueño; ordena los avisos.</summary>
    public DateTime ChangedAtUtc { get; private set; }
    public DateTime ReceivedAtUtc { get; private set; }

    public static Result<QuotaEnforcementModeProjection> Create(
        string key,
        string ownerContext,
        QuotaEnforcementState mode,
        DateTime changedAtUtc,
        DateTime receivedAtUtc
    )
    {
        if (string.IsNullOrWhiteSpace(key) || key.Length > KeyMaxLength)
            return Result.Failure<QuotaEnforcementModeProjection>(
                new Error("QuotaMode.InvalidKey", "The key is required and must be 100 characters or fewer.")
            );
        if (string.IsNullOrWhiteSpace(ownerContext) || ownerContext.Length > OwnerMaxLength)
            return Result.Failure<QuotaEnforcementModeProjection>(
                new Error("QuotaMode.InvalidOwner", "The owner is required and must be 50 characters or fewer.")
            );

        return Result.Success(
            new QuotaEnforcementModeProjection
            {
                Id = Guid.NewGuid(),
                Key = key,
                OwnerContext = ownerContext,
                Mode = mode,
                ChangedAtUtc = changedAtUtc,
                ReceivedAtUtc = receivedAtUtc,
            }
        );
    }

    /// <summary>Aplica el aviso si no es más viejo que el vigente. Uno repetido se vuelve a aplicar (idempotente).</summary>
    public bool ApplyIfNotOlder(
        string ownerContext,
        QuotaEnforcementState mode,
        DateTime changedAtUtc,
        DateTime receivedAtUtc
    )
    {
        if (changedAtUtc < ChangedAtUtc)
            return false;
        OwnerContext = ownerContext;
        Mode = mode;
        ChangedAtUtc = changedAtUtc;
        ReceivedAtUtc = receivedAtUtc;
        return true;
    }
}
