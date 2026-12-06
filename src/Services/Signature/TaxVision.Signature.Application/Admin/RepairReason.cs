using BuildingBlocks.Results;

namespace TaxVision.Signature.Application.Admin;

/// <summary>Regla común de las reparaciones de plataforma: oficina válida (si se exige) y motivo de 10 a 500 caracteres.</summary>
public static class RepairReason
{
    public const int MinLength = 10;
    public const int MaxLength = 500;

    /// <summary>Error de validación, o null si el pedido es válido.</summary>
    public static Error? Validate(Guid? tenantId, bool tenantRequired, string? reason)
    {
        if (tenantRequired && (tenantId is null || tenantId == Guid.Empty))
            return new Error("Validation.Failed", "tenantId is required.");
        var length = reason?.Trim().Length ?? 0;
        return length is < MinLength or > MaxLength
            ? new Error("Validation.Failed", $"A reason of {MinLength} to {MaxLength} characters is required.")
            : null;
    }
}
