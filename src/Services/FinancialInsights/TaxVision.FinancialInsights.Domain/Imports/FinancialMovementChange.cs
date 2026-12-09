using BuildingBlocks.Domain;

namespace TaxVision.FinancialInsights.Domain.Imports;

/// <summary>
/// Historial de un movimiento: una fila por campo cambiado, solo de inserción. El valor que leyó la IA es el
/// "anterior" del primer cambio de cada campo.
/// </summary>
public sealed class FinancialMovementChange : ITenantOwned
{
    public const int MaxFieldLength = 32;
    public const int MaxValueLength = FinancialMovement.MaxDescriptionLength;
    public const int MaxReasonLength = 500;

    private FinancialMovementChange() { }

    public Guid Id { get; private set; }
    public Guid TenantId { get; private set; }
    public Guid MovementId { get; private set; }
    public string Field { get; private set; } = string.Empty;
    public string OldValue { get; private set; } = string.Empty;
    public string NewValue { get; private set; } = string.Empty;
    public string? Reason { get; private set; }

    // Quién corrigió: procedencia, el retiro del usuario no la toca.
    [UserReference(UserReferenceKind.Provenance)]
    public Guid ChangedBy { get; private set; }

    public DateTime ChangedAtUtc { get; private set; }

    // Un intento de moverlo de tenant se ignora; nace con el del movimiento.
    void ITenantOwned.SetTenant(Guid tenantId)
    {
        if (TenantGuard.CanAssign(TenantId, tenantId).IsSuccess)
            TenantId = tenantId;
    }

    internal static FinancialMovementChange Record(
        FinancialMovement movement,
        string field,
        string oldValue,
        string newValue,
        string? reason,
        Guid changedBy,
        DateTime changedAtUtc
    ) =>
        new()
        {
            Id = Guid.NewGuid(),
            TenantId = movement.TenantId,
            MovementId = movement.Id,
            Field = field,
            OldValue = oldValue,
            NewValue = newValue,
            Reason = reason,
            ChangedBy = changedBy,
            ChangedAtUtc = changedAtUtc,
        };
}
