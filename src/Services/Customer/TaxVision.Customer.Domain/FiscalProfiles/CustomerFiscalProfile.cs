using BuildingBlocks.Domain;
using BuildingBlocks.Results;

namespace TaxVision.Customer.Domain.FiscalProfiles;

public sealed class CustomerFiscalProfile : TenantEntity
{
    private CustomerFiscalProfile() { }

    public Guid CustomerId { get; private set; }
    public FiscalSubjectKind SubjectKind { get; private set; }

    // D-4: los tres son null mientras el SSN/EIN está pendiente; se llenan juntos al registrarlo.
    public byte[]? TaxIdentifierCipher { get; private set; }
    public string? TaxIdentifierBlindIndex { get; private set; }
    public string? TaxIdentifierLast4 { get; private set; }

    public bool HasTaxIdentifier => TaxIdentifierCipher is not null;

    // B-9/X-9: versión de la clave con la que está cifrado el tax identifier. Hace el sweep filtrable en SQL
    // (WHERE != actual) y acota la ventana del lookup dual. Default 1 = clave/formato legacy de hoy.
    public short TaxIdentifierKeyVersion { get; private set; } = 1;
    public FilingStatus? FilingStatus { get; private set; }

    /// <summary>F3-01 (SP-30): AGI cifrado con la clave del servicio (texto invariante).</summary>
    public byte[]? PriorYearAgiCipher { get; private set; }

    /// <summary>AGI en claro de antes del cifrado; el job lo pasa a <see cref="PriorYearAgiCipher"/> y lo vacía.</summary>
    public decimal? LegacyPriorYearAgi { get; private set; }
    public bool IsReturningCustomer { get; private set; }
    public byte[]? RefundBankAccountCipher { get; private set; }
    public byte[]? RefundBankRoutingCipher { get; private set; }
    public DateTime UpdatedAtUtc { get; private set; }

    [UserReference(UserReferenceKind.Provenance)]
    public Guid UpdatedByUserId { get; private set; }

    internal static Result<CustomerFiscalProfile> Create(
        Guid tenantId,
        Guid customerId,
        FiscalSubjectKind subjectKind,
        byte[] taxIdentifierCipher,
        string taxIdentifierBlindIndex,
        string taxIdentifierLast4,
        Guid updatedByUserId,
        FilingStatus? filingStatus = null,
        byte[]? priorYearAgiCipher = null,
        bool isReturningCustomer = false,
        short taxIdentifierKeyVersion = 1
    )
    {
        if (customerId == Guid.Empty)
            return Result.Failure<CustomerFiscalProfile>(
                new Error("FiscalProfile.Customer", "CustomerId is required.")
            );
        if (taxIdentifierCipher is null || taxIdentifierCipher.Length == 0)
            return Result.Failure<CustomerFiscalProfile>(
                new Error("FiscalProfile.TaxId", "Tax identifier cipher is required.")
            );
        if (string.IsNullOrWhiteSpace(taxIdentifierBlindIndex))
            return Result.Failure<CustomerFiscalProfile>(
                new Error("FiscalProfile.BlindIndex", "Tax identifier blind index is required.")
            );
        if (string.IsNullOrWhiteSpace(taxIdentifierLast4) || taxIdentifierLast4.Length != 4)
            return Result.Failure<CustomerFiscalProfile>(new Error("FiscalProfile.Last4", "Last 4 digits required."));
        if (updatedByUserId == Guid.Empty)
            return Result.Failure<CustomerFiscalProfile>(
                new Error("FiscalProfile.UpdatedBy", "UpdatedByUserId is required.")
            );

        var entity = new CustomerFiscalProfile
        {
            Id = Guid.Empty,
            CustomerId = customerId,
            SubjectKind = subjectKind,
            TaxIdentifierCipher = taxIdentifierCipher,
            TaxIdentifierBlindIndex = taxIdentifierBlindIndex,
            TaxIdentifierLast4 = taxIdentifierLast4,
            TaxIdentifierKeyVersion = taxIdentifierKeyVersion,
            FilingStatus = filingStatus,
            PriorYearAgiCipher = priorYearAgiCipher,
            IsReturningCustomer = isReturningCustomer,
            UpdatedAtUtc = DateTime.UtcNow,
            UpdatedByUserId = updatedByUserId,
        };
        entity.SetTenant(tenantId);
        return Result.Success(entity);
    }

    /// <summary>Perfil con el SSN/EIN pendiente: guarda filing status, AGI y "cliente recurrente".</summary>
    internal static Result<CustomerFiscalProfile> CreatePending(
        Guid tenantId,
        Guid customerId,
        FiscalSubjectKind subjectKind,
        Guid updatedByUserId,
        FilingStatus? filingStatus,
        byte[]? priorYearAgiCipher,
        bool isReturningCustomer,
        short taxIdentifierKeyVersion
    )
    {
        if (customerId == Guid.Empty)
            return Result.Failure<CustomerFiscalProfile>(
                new Error("FiscalProfile.Customer", "CustomerId is required.")
            );
        if (updatedByUserId == Guid.Empty)
            return Result.Failure<CustomerFiscalProfile>(
                new Error("FiscalProfile.UpdatedBy", "UpdatedByUserId is required.")
            );

        var entity = new CustomerFiscalProfile
        {
            Id = Guid.Empty,
            CustomerId = customerId,
            SubjectKind = subjectKind,
            TaxIdentifierKeyVersion = taxIdentifierKeyVersion,
            FilingStatus = filingStatus,
            PriorYearAgiCipher = priorYearAgiCipher,
            IsReturningCustomer = isReturningCustomer,
            UpdatedAtUtc = DateTime.UtcNow,
            UpdatedByUserId = updatedByUserId,
        };
        entity.SetTenant(tenantId);
        return Result.Success(entity);
    }

    public void Update(
        FilingStatus? filingStatus,
        byte[]? priorYearAgiCipher,
        bool isReturningCustomer,
        Guid updatedByUserId
    )
    {
        FilingStatus = filingStatus;
        PriorYearAgiCipher = priorYearAgiCipher;
        LegacyPriorYearAgi = null;
        IsReturningCustomer = isReturningCustomer;
        UpdatedAtUtc = DateTime.UtcNow;
        UpdatedByUserId = updatedByUserId;
    }

    public void SetRefundBank(byte[]? accountCipher, byte[]? routingCipher, Guid updatedByUserId)
    {
        RefundBankAccountCipher = accountCipher;
        RefundBankRoutingCipher = routingCipher;
        UpdatedAtUtc = DateTime.UtcNow;
        UpdatedByUserId = updatedByUserId;
    }

    public void ReplaceTaxIdentifier(
        byte[] cipher,
        string blindIndex,
        string last4,
        FiscalSubjectKind subjectKind,
        Guid updatedByUserId,
        short keyVersion = 1
    )
    {
        TaxIdentifierCipher = cipher;
        TaxIdentifierBlindIndex = blindIndex;
        TaxIdentifierLast4 = last4;
        TaxIdentifierKeyVersion = keyVersion;
        SubjectKind = subjectKind;
        UpdatedAtUtc = DateTime.UtcNow;
        UpdatedByUserId = updatedByUserId;
    }

    // B-9/X-9: re-cifrado del sweep de rotación. Reemplaza cipher + blind index + versión sin tocar last4,
    // subject ni la auditoría (no es una edición del usuario, es una migración de clave).
    public void ReEncryptTaxIdentifier(byte[] cipher, string blindIndex, short keyVersion)
    {
        TaxIdentifierCipher = cipher;
        TaxIdentifierBlindIndex = blindIndex;
        TaxIdentifierKeyVersion = keyVersion;
    }

    // B-9/X-9: re-cifrado de las cifras bancarias del refund (no llevan blind index). La versión la gobierna
    // el tax identifier: todas las cifras de la fila se reescriben juntas en el mismo pase.
    // B-9/X-9: sin SSN no hay identificador que re-cifrar; la fila solo pasa a la versión actual.
    public void AdoptKeyVersion(short keyVersion) => TaxIdentifierKeyVersion = keyVersion;

    /// <summary>F3-01 (SP-30): el job pasa el AGI en claro a su versión cifrada (no es una edición del usuario).</summary>
    public void MoveLegacyAgi(byte[] cipher)
    {
        PriorYearAgiCipher = cipher;
        LegacyPriorYearAgi = null;
    }

    // Rotación de clave: el AGI viaja con la fila como las cifras bancarias.
    public void ReEncryptAgi(byte[]? cipher) => PriorYearAgiCipher = cipher;

    public void ReEncryptRefundBank(byte[]? accountCipher, byte[]? routingCipher)
    {
        RefundBankAccountCipher = accountCipher;
        RefundBankRoutingCipher = routingCipher;
    }
}
