using BuildingBlocks.Domain;
using BuildingBlocks.Results;
using TaxVision.Sms.Domain.ValueObjects;

namespace TaxVision.Sms.Domain.OptOut;

/// <summary>
/// Fuente única de consentimiento por `(tenant, customer, número)`. STOP → <see cref="SmsOptOutStatus.OptedOut"/>
/// (corta todo envío); START → Subscribed. Idempotente (procesado por webhook inbound que puede reintentar).
/// Tenant-owned para consultas del tenant; el webhook inbound resuelve por `(tenant, phone)` con IgnoreQueryFilters.
/// </summary>
public sealed class SmsOptOut : TenantEntity
{
    public Guid CustomerId { get; private set; }
    public string PhoneE164 { get; private set; } = default!;
    public SmsOptOutStatus Status { get; private set; }
    public string? LastKeyword { get; private set; }
    public DateTime? OptedOutAtUtc { get; private set; }
    public DateTime? OptedInAtUtc { get; private set; }
    public DateTime UpdatedAtUtc { get; private set; }

    // CA-06: prueba del último alta manual: quién la registró, el texto que aceptó la persona y una evidencia.
    public const int MaxDisclosureLength = 2000;
    public const int MaxEvidenceLength = 500;

    [UserReference(UserReferenceKind.Provenance)]
    public Guid? OptedInByUserId { get; private set; }
    public string? OptInDisclosure { get; private set; }
    public string? OptInEvidence { get; private set; }

    private SmsOptOut() { }

    public static SmsOptOut CreateSubscribed(Guid tenantId, Guid customerId, PhoneE164 phone, DateTime nowUtc)
    {
        var optOut = new SmsOptOut
        {
            CustomerId = customerId,
            PhoneE164 = phone.Value,
            Status = SmsOptOutStatus.Subscribed,
            UpdatedAtUtc = nowUtc,
        };
        optOut.SetTenant(tenantId);
        return optOut;
    }

    public Result OptOut(string keyword, DateTime nowUtc)
    {
        Status = SmsOptOutStatus.OptedOut;
        LastKeyword = keyword;
        OptedOutAtUtc = nowUtc;
        UpdatedAtUtc = nowUtc;
        return Result.Success();
    }

    public Result OptIn(string keyword, DateTime nowUtc)
    {
        Status = SmsOptOutStatus.Subscribed;
        LastKeyword = keyword;
        OptedInAtUtc = nowUtc;
        UpdatedAtUtc = nowUtc;
        return Result.Success();
    }

    /// <summary>CA-06: alta manual del personal. Pide el texto que aceptó la persona y quién la registra.</summary>
    public static Result ValidateStaffOptIn(Guid byUserId, string? disclosure, string? evidence)
    {
        if (byUserId == Guid.Empty)
            return Result.Failure(SmsErrors.ConsentActorRequired);
        if (string.IsNullOrWhiteSpace(disclosure))
            return Result.Failure(SmsErrors.ConsentProofRequired);
        return disclosure.Trim().Length > MaxDisclosureLength || evidence?.Trim().Length > MaxEvidenceLength
            ? Result.Failure(SmsErrors.ConsentProofTooLong)
            : Result.Success();
    }

    public Result OptInByStaff(Guid byUserId, string? disclosure, string? evidence, DateTime nowUtc)
    {
        var valid = ValidateStaffOptIn(byUserId, disclosure, evidence);
        if (valid.IsFailure)
            return valid;
        OptedInByUserId = byUserId;
        OptInDisclosure = disclosure!.Trim();
        OptInEvidence = string.IsNullOrWhiteSpace(evidence) ? null : evidence.Trim();
        return OptIn(ManualKeyword, nowUtc);
    }

    private const string ManualKeyword = "manual";

    public bool IsOptedOut => Status == SmsOptOutStatus.OptedOut;
}
