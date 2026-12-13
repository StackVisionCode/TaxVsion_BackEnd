using BuildingBlocks.Domain;
using BuildingBlocks.Results;
using TaxVision.Campaigns.Domain.Campaigns;

namespace TaxVision.Campaigns.Domain.Consent;

/// <summary>CA-04 (D-74): cómo se obtuvo el consentimiento de marketing.</summary>
public enum ConsentSource
{
    /// <summary>La persona lo marcó en un formulario (web o papel).</summary>
    WebForm = 0,

    /// <summary>Vino en una importación; quien importa da fe de la prueba.</summary>
    Import = 1,

    /// <summary>Un empleado lo registró a mano (en persona o por teléfono).</summary>
    Manual = 2,

    /// <summary>La persona escribió una palabra clave (START, JOIN…).</summary>
    Keyword = 3,
}

/// <summary>La prueba que trae quien registra el consentimiento: fuente, texto mostrado y evidencia opcional.</summary>
public sealed record ConsentProof(ConsentSource Source, string? DisclosureText, string? Evidence = null);

/// <summary>
/// CA-04 (D-74): prueba de consentimiento de marketing por canal y destino (correo o teléfono normalizado). Solo se
/// agrega, nunca se edita: guarda quién la registró, cuándo, cómo y el texto que se le mostró a la persona.
/// </summary>
public sealed class MarketingConsent : TenantEntity
{
    public const int MaxDestinationLength = 320;
    public const int MaxDisclosureLength = 2000;
    public const int MaxEvidenceLength = 500;

    private MarketingConsent() { }

    public CampaignChannel Channel { get; private set; }
    public string Destination { get; private set; } = default!;
    public Guid? ContactId { get; private set; }
    public ConsentSource Source { get; private set; }
    public string DisclosureText { get; private set; } = default!;
    public string? Evidence { get; private set; }

    [UserReference(UserReferenceKind.Provenance, Note = "Quién registró la prueba; auditoría TCPA/CAN-SPAM.")]
    public Guid CapturedByUserId { get; private set; }
    public DateTime CapturedAtUtc { get; private set; }

    /// <summary>
    /// D-79: cuándo se purgó la oficina. Desde ahí la fila guarda solo la prueba (destino, canal, fecha, fuente y
    /// texto) y un job la borra cuando vence el plazo de la política.
    /// </summary>
    public DateTime? TenantPurgedAtUtc { get; private set; }

    /// <summary>Los canales que piden prueba: correo y SMS.</summary>
    public static bool IsConsentChannel(CampaignChannel channel) =>
        channel is CampaignChannel.Email or CampaignChannel.Sms;

    public static Result<MarketingConsent> Record(
        Guid tenantId,
        CampaignChannel channel,
        string? destination,
        Guid? contactId,
        ConsentProof proof,
        Guid capturedByUserId,
        DateTime nowUtc
    )
    {
        if (tenantId == Guid.Empty)
            return Result.Failure<MarketingConsent>(MarketingConsentErrors.TenantRequired);
        if (!IsConsentChannel(channel))
            return Result.Failure<MarketingConsent>(MarketingConsentErrors.ChannelInvalid);
        if (string.IsNullOrWhiteSpace(destination) || destination.Trim().Length > MaxDestinationLength)
            return Result.Failure<MarketingConsent>(MarketingConsentErrors.DestinationRequired);
        if (capturedByUserId == Guid.Empty)
            return Result.Failure<MarketingConsent>(MarketingConsentErrors.ActorRequired);
        if (!Enum.IsDefined(proof.Source))
            return Result.Failure<MarketingConsent>(MarketingConsentErrors.SourceInvalid);
        if (string.IsNullOrWhiteSpace(proof.DisclosureText))
            return Result.Failure<MarketingConsent>(MarketingConsentErrors.DisclosureRequired);
        if (proof.DisclosureText.Trim().Length > MaxDisclosureLength)
            return Result.Failure<MarketingConsent>(MarketingConsentErrors.DisclosureTooLong);
        if (proof.Evidence is { } evidence && evidence.Trim().Length > MaxEvidenceLength)
            return Result.Failure<MarketingConsent>(MarketingConsentErrors.EvidenceTooLong);

        var consent = new MarketingConsent
        {
            Id = Guid.NewGuid(),
            Channel = channel,
            Destination = destination.Trim(),
            ContactId = contactId,
            Source = proof.Source,
            DisclosureText = proof.DisclosureText.Trim(),
            Evidence = string.IsNullOrWhiteSpace(proof.Evidence) ? null : proof.Evidence.Trim(),
            CapturedByUserId = capturedByUserId,
            CapturedAtUtc = nowUtc,
        };
        consent.SetTenant(tenantId);
        return Result.Success(consent);
    }
}

public static class MarketingConsentErrors
{
    public static readonly Error TenantRequired = new("MarketingConsent.Tenant", "TenantId is required.");

    public static readonly Error ChannelInvalid = new(
        "MarketingConsent.ChannelInvalid",
        "Consent proof is recorded for email or SMS only."
    );

    public static readonly Error DestinationRequired = new(
        "MarketingConsent.DestinationRequired",
        "The contact needs an email for email consent and a phone number for SMS consent."
    );

    public static readonly Error ActorRequired = new(
        "MarketingConsent.ActorRequired",
        "The person who records the consent is required."
    );

    public static readonly Error SourceInvalid = new(
        "MarketingConsent.SourceInvalid",
        "Choose how the consent was obtained."
    );

    public static readonly Error DisclosureRequired = new(
        "MarketingConsent.DisclosureRequired",
        "Enter the consent text the person agreed to."
    );

    public static readonly Error DisclosureTooLong = new(
        "MarketingConsent.DisclosureTooLong",
        "The consent text is too long."
    );

    public static readonly Error EvidenceTooLong = new(
        "MarketingConsent.EvidenceTooLong",
        "The evidence note is too long."
    );

    public static readonly Error ProofRequired = new(
        "MarketingConsent.ProofRequired",
        "Record new consent proof to subscribe this contact again."
    );
}
