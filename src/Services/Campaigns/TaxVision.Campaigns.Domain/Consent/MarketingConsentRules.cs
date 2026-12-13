using BuildingBlocks.Results;
using BuildingBlocks.TimeZones;
using TaxVision.Campaigns.Domain.Scheduling;

namespace TaxVision.Campaigns.Domain.Consent;

/// <summary>
/// CA-03/CA-04: valores vigentes de la política de consentimiento. La franja de SMS rige en la hora del destinatario;
/// si no se sabe su zona, rige la franja de respaldo en hora del Este, que es legal en todas las zonas de EE. UU.
/// </summary>
public sealed record MarketingConsentRules(
    bool SmsProofRequired,
    TimeOnly SmsWindowOpens,
    TimeOnly SmsWindowCloses,
    TimeOnly FallbackWindowOpens,
    TimeOnly FallbackWindowCloses,
    int PurgedProofRetentionYears = MarketingConsentRules.DefaultPurgedProofRetentionYears
)
{
    /// <summary>TCPA: de 8:00 a 21:00 en la hora del destinatario.</summary>
    public static readonly TimeOnly LegalOpens = new(8, 0);
    public static readonly TimeOnly LegalCloses = new(21, 0);

    /// <summary>
    /// Franja común a todas las zonas de los estados: 8:00 en Hawái son las 14:00 del Este en verano, y 21:00 del Este
    /// es lo último que se puede en el Este.
    /// </summary>
    public static readonly TimeOnly FallbackLegalOpens = new(14, 0);
    public static readonly TimeOnly FallbackLegalCloses = new(21, 0);

    public const string FallbackZoneId = "America/New_York";

    /// <summary>
    /// D-79: años que se guarda la prueba de consentimiento de una oficina purgada (Términos 25.7). El piso es el
    /// plazo de prescripción de la TCPA (4 años).
    /// </summary>
    public const int DefaultPurgedProofRetentionYears = 5;
    public const int MinPurgedProofRetentionYears = 4;
    public const int MaxPurgedProofRetentionYears = 10;

    public static MarketingConsentRules Default { get; } =
        new(true, LegalOpens, LegalCloses, FallbackLegalOpens, FallbackLegalCloses);

    public static Result ValidateSmsWindow(TimeOnly opens, TimeOnly closes)
    {
        if (opens >= closes)
            return Result.Failure(MarketingConsentPolicyErrors.WindowInverted);
        return opens < LegalOpens || closes > LegalCloses
            ? Result.Failure(MarketingConsentPolicyErrors.SmsWindowOutsideLaw)
            : Result.Success();
    }

    public static Result ValidatePurgedProofRetention(int years) =>
        years is < MinPurgedProofRetentionYears or > MaxPurgedProofRetentionYears
            ? Result.Failure(MarketingConsentPolicyErrors.PurgedProofRetentionOutOfRange)
            : Result.Success();

    public static Result ValidateFallbackWindow(TimeOnly opens, TimeOnly closes)
    {
        if (opens >= closes)
            return Result.Failure(MarketingConsentPolicyErrors.WindowInverted);
        return opens < FallbackLegalOpens || closes > FallbackLegalCloses
            ? Result.Failure(MarketingConsentPolicyErrors.FallbackWindowOutsideLaw)
            : Result.Success();
    }

    /// <summary>
    /// Null si el SMS de marketing puede salir en <paramref name="atUtc"/>; si no, cuándo abre. Con zonas conocidas
    /// tiene que caer dentro de la franja en todas (un estado partido usa sus dos zonas); la franja de la oficina, si
    /// la acortó, también se respeta en la hora del destinatario. Sin zona, la franja de respaldo.
    /// </summary>
    public DateTime? NextSmsOpening(
        DateTime atUtc,
        IReadOnlyList<ResolvedTimeZone> recipientZones,
        TimeOnly? officeOpens = null,
        TimeOnly? officeCloses = null
    )
    {
        var fallback = ResolvedTimeZone.Resolve(FallbackZoneId);
        if (recipientZones.Count == 0)
            return SmsSendWindow.NextOpening(atUtc, fallback, FallbackWindowOpens, FallbackWindowCloses);

        var (opens, closes) = Narrowed(officeOpens, officeCloses);
        var candidate = atUtc;
        // Zonas vecinas convergen en dos vueltas; el tope evita un bucle si no hay franja común.
        for (var round = 0; round < 8; round++)
        {
            DateTime? latest = null;
            foreach (var zone in recipientZones)
                if (
                    SmsSendWindow.NextOpening(candidate, zone, opens, closes) is { } opening
                    && (latest is null || opening > latest)
                )
                    latest = opening;
            if (latest is null)
                return candidate == atUtc ? null : candidate;
            candidate = latest.Value;
        }

        return SmsSendWindow.NextOpening(atUtc, fallback, FallbackWindowOpens, FallbackWindowCloses);
    }

    // La franja de la oficina solo acorta la de la plataforma; si no se cruzan, manda la de la plataforma.
    private (TimeOnly Opens, TimeOnly Closes) Narrowed(TimeOnly? officeOpens, TimeOnly? officeCloses)
    {
        var opens = officeOpens is { } o && o > SmsWindowOpens ? o : SmsWindowOpens;
        var closes = officeCloses is { } c && c < SmsWindowCloses ? c : SmsWindowCloses;
        return opens < closes ? (opens, closes) : (SmsWindowOpens, SmsWindowCloses);
    }
}
