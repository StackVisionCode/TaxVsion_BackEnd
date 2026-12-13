using BuildingBlocks.Domain;
using BuildingBlocks.Results;

namespace TaxVision.CloudStorage.Domain.Files;

/// <summary>
/// PB-11: copia local del plazo de conservación y del legal hold de una solicitud de Firmas (Id = la solicitud).
/// Con ella la biblioteca no deja borrar el PDF firmado ni el acta antes de tiempo. Gana el estado más nuevo.
/// </summary>
public sealed class SignatureRequestRetention : TenantEntity
{
    private SignatureRequestRetention() { }

    public DateTime? CompletedAtUtc { get; private set; }
    public DateTime? RetainUntilUtc { get; private set; }
    public bool LegalHold { get; private set; }
    public DateTime ChangedAtUtc { get; private set; }

    public static SignatureRequestRetention Create(
        Guid tenantId,
        Guid signatureRequestId,
        DateTime? completedAtUtc,
        DateTime? retainUntilUtc,
        bool legalHold,
        DateTime changedAtUtc
    )
    {
        var retention = new SignatureRequestRetention
        {
            Id = signatureRequestId,
            CompletedAtUtc = completedAtUtc,
            RetainUntilUtc = retainUntilUtc,
            LegalHold = legalHold,
            ChangedAtUtc = changedAtUtc,
        };
        retention.SetTenant(tenantId);
        return retention;
    }

    /// <summary>Aplica un estado si no es más viejo que el guardado. False = se descartó.</summary>
    public bool Apply(DateTime? completedAtUtc, DateTime? retainUntilUtc, bool legalHold, DateTime changedAtUtc)
    {
        if (changedAtUtc < ChangedAtUtc)
            return false;
        CompletedAtUtc = completedAtUtc;
        RetainUntilUtc = retainUntilUtc;
        LegalHold = legalHold;
        ChangedAtUtc = changedAtUtc;
        return true;
    }

    /// <summary>Por qué no se puede borrar hoy, o null si ya se puede. Sin fin de plazo conocido no se borra.</summary>
    public Error? BlocksDeletion(DateTime nowUtc) =>
        LegalHold ? FileErrors.SignatureLegalHold
        : RetainUntilUtc is not { } until || until > nowUtc ? FileErrors.SignatureRetention
        : null;
}
