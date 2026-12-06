using BuildingBlocks.Domain;
using BuildingBlocks.Results;

namespace TaxVision.Postmaster.Domain.Suppression;

public enum SuppressionReason
{
    HardBounce,
    Complaint,
    Manual,
    AbuseReport,
}

/// <summary>
/// Entrada en la lista negra de destinatarios que Postmaster nunca debe intentar enviar.
/// <c>(TenantId, EmailAddress)</c> ES la identidad (PK compuesta) — mismo criterio que
/// <c>EmailIdempotency</c>. Append-only en la práctica: se reemplaza (no se acumulan duplicados)
/// vía <see cref="Reactivate"/> si la misma dirección se vuelve a suprimir tras ser removida.
/// </summary>
public sealed class SuppressionListEntry
{
    private SuppressionListEntry() { }

    /// <summary>Id para actuar sobre la entrada sin mostrar la dirección (consola de plataforma).</summary>
    public Guid Id { get; private set; }

    public Guid TenantId { get; private set; }
    public string EmailAddress { get; private set; } = default!;
    public SuppressionReason Reason { get; private set; }
    public DateTime AddedAtUtc { get; private set; }

    [UserReference(UserReferenceKind.Provenance)]
    public Guid? AddedByUserId { get; private set; }
    public string? Notes { get; private set; }

    public static Result<SuppressionListEntry> Create(
        Guid tenantId,
        string emailAddress,
        SuppressionReason reason,
        Guid? addedByUserId,
        string? notes,
        DateTime addedAtUtc
    )
    {
        if (tenantId == Guid.Empty)
            return Result.Failure<SuppressionListEntry>(
                new Error("SuppressionListEntry.Tenant", "Tenant is required.")
            );

        var address = ValueObjects.EmailAddress.Create(emailAddress);
        if (address.IsFailure)
            return Result.Failure<SuppressionListEntry>(
                new Error("SuppressionListEntry.EmailAddress", $"'{emailAddress}' is not a valid email address.")
            );

        if (notes is { Length: > 1000 })
            return Result.Failure<SuppressionListEntry>(
                new Error("SuppressionListEntry.Notes", "Notes must be at most 1000 chars.")
            );

        return Result.Success(
            new SuppressionListEntry
            {
                Id = Guid.NewGuid(),
                TenantId = tenantId,
                EmailAddress = address.Value.Value,
                Reason = reason,
                AddedByUserId = addedByUserId,
                Notes = notes,
                AddedAtUtc = addedAtUtc,
            }
        );
    }

    /// <summary>
    /// El proveedor nos avisó un rebote duro o una queja. SMTP2GO también suprime quejas y bajas; esta
    /// es nuestra copia para no depender de él (y para cuando se cambie de proveedor).
    /// </summary>
    public static Result<SuppressionListEntry> CreateFromFeedback(
        Guid tenantId,
        string emailAddress,
        SuppressionReason reason,
        string source,
        Guid sentMessageId,
        DateTime addedAtUtc
    ) =>
        reason is SuppressionReason.HardBounce or SuppressionReason.Complaint
            ? Create(
                tenantId,
                emailAddress,
                reason,
                addedByUserId: null,
                $"Automatic: {source} reported {reason} for message {sentMessageId:N}.",
                addedAtUtc
            )
            : Result.Failure<SuppressionListEntry>(
                new Error("SuppressionListEntry.Reason", "Only hard bounces and complaints suppress automatically.")
            );

    /// <summary>
    /// La dirección vuelve a suprimirse (ej. nuevo hard bounce) — refresca motivo y fecha. Una queja de spam no cambia
    /// a otro motivo: sería la puerta para quitarla después.
    /// </summary>
    public Result Reactivate(SuppressionReason reason, Guid? addedByUserId, string? notes, DateTime addedAtUtc)
    {
        if (Reason == SuppressionReason.Complaint && reason != SuppressionReason.Complaint)
            return Result.Failure(ComplaintNeverLifted);

        Reason = reason;
        AddedByUserId = addedByUserId;
        Notes = notes;
        AddedAtUtc = addedAtUtc;
        return Result.Success();
    }

    public static readonly Error ComplaintNeverLifted = new(
        "SuppressionListEntry.ComplaintNeverLifted",
        "Spam complaints are never lifted."
    );

    /// <summary>Decisión del dueño: la oficina tampoco quita una queja de spam.</summary>
    public Result EnsureOfficeCanRemove() =>
        Reason == SuppressionReason.Complaint ? Result.Failure(ComplaintNeverLifted) : Result.Success();

    /// <summary>
    /// V2-F8-L06 (decisión del dueño): el operador solo levanta supresiones por rebote. Una queja de spam nunca se
    /// levanta; las manuales y las de abuso son decisión de la oficina.
    /// </summary>
    public Result EnsureOperatorCanLift() =>
        Reason switch
        {
            SuppressionReason.HardBounce => Result.Success(),
            SuppressionReason.Complaint => Result.Failure(ComplaintNeverLifted),
            _ => Result.Failure(
                new Error("SuppressionListEntry.NotABounce", "Only bounce suppressions can be lifted by an operator.")
            ),
        };

    public static string? NormalizeAddress(string address)
    {
        var parsed = ValueObjects.EmailAddress.Create(address);
        return parsed.IsSuccess ? parsed.Value.Value : null;
    }
}
