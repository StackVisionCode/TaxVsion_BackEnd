using TaxVision.Referrals.Domain.Attributions;

namespace TaxVision.Referrals.Domain.Fraud;

/// <summary>Lo que Growth sabe del dueño de una oficina: el HMAC de su email normalizado y si es desechable.</summary>
public sealed record OfficeOwnerSignals(string? OwnerSubjectId, bool OwnerEmailDisposable);

public enum ReferralFraudVerdict
{
    Clear,
    Review,
    Block,
}

public sealed record ReferralFraudFinding(ReferralFraudVerdict Verdict, string? Signal)
{
    public static readonly ReferralFraudFinding Clear = new(ReferralFraudVerdict.Clear, null);
}

/// <summary>
/// Regla de negocio: una oficina no gana premio por referirse a sí misma. Solo la coincidencia exacta (el mismo
/// usuario o la misma oficina) se bloquea sola; el mismo email normalizado o un email desechable van a revisión.
/// </summary>
public static class ReferralFraudScreen
{
    public const string SameUser = "SameUser";
    public const string SameOwnerEmail = "SameOwnerEmail";
    public const string DisposableRefereeEmail = "DisposableRefereeEmail";
    public const string RefereeOwnerUnknown = "RefereeOwnerUnknown";

    public static ReferralFraudFinding Evaluate(
        ReferralAttribution attribution,
        OfficeOwnerSignals? referee,
        OfficeOwnerSignals? referrer
    )
    {
        if (attribution.RefereeTenantId is not { } refereeTenant)
            return ReferralFraudFinding.Clear;

        var sameUser = attribution.RefereeUserId is { } user && user == attribution.ReferrerUserId;
        if (sameUser || refereeTenant == attribution.ReferrerId)
            return new(ReferralFraudVerdict.Block, SameUser);

        if (referee?.OwnerSubjectId is { } refereeSubject && refereeSubject == referrer?.OwnerSubjectId)
            return new(ReferralFraudVerdict.Review, SameOwnerEmail);

        return referee?.OwnerEmailDisposable == true
            ? new(ReferralFraudVerdict.Review, DisposableRefereeEmail)
            : ReferralFraudFinding.Clear;
    }

    /// <summary>
    /// Antes de acreditar se repite la revisión con lo que se sabe hoy. Si el dueño de la oficina referida sigue sin
    /// identidad conocida (su email nunca llegó), no se pudo revisar: el premio va a revisión en vez de acreditarse.
    /// </summary>
    public static ReferralFraudFinding EvaluateBeforeCredit(
        ReferralAttribution attribution,
        OfficeOwnerSignals? referee,
        OfficeOwnerSignals? referrer
    ) =>
        attribution.RefereeTenantId is null || referee?.OwnerSubjectId is null
            ? new(ReferralFraudVerdict.Review, RefereeOwnerUnknown)
            : Evaluate(attribution, referee, referrer);
}
