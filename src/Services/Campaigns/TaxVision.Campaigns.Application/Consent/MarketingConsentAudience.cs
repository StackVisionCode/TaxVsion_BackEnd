using TaxVision.Campaigns.Application.Consent.Abstractions;
using TaxVision.Campaigns.Application.Unsubscribes;
using TaxVision.Campaigns.Domain.Campaigns;
using TaxVision.Campaigns.Domain.Runs;

namespace TaxVision.Campaigns.Application.Consent;

/// <summary>
/// F1-04: exclusiones legales de la audiencia, con motivo visible en el run. CA-04 (TCPA): un SMS de marketing sale
/// solo a un número con prueba de consentimiento; la regla no se puede apagar. CA-08 (CAN-SPAM, D-16): sin dirección
/// postal de la oficina no sale ningún correo de campaña.
/// </summary>
public static class MarketingConsentAudience
{
    public const string NoSmsConsentReason = "no_sms_consent";
    public const string NoPostalAddressReason = "no_postal_address";

    /// <summary>PB-13: el cliente apagó los SMS de campañas (su contacto tiene la baja de SMS).</summary>
    public const string SmsOptedOutReason = "opted_out";

    public static async Task<IReadOnlyList<RunRecipientDraft>> ExcludeAsync(
        Guid tenantId,
        IReadOnlyList<RunRecipientDraft> units,
        IMarketingConsentRepository? consents,
        IOfficeFooterRefRepository? offices,
        CancellationToken ct
    )
    {
        var proven = await ProvenPhonesAsync(tenantId, units, consents, ct);
        var optedOut = await SmsOptedOutPhonesAsync(tenantId, units, consents, ct);
        var hasPostalAddress = await HasPostalAddressAsync(tenantId, units, offices, ct);
        return
        [
            .. units.Select(unit =>
                unit.SkipReason is not null ? unit
                : unit.Channel == CampaignChannel.Sms && optedOut.Contains(unit.PhoneE164 ?? "")
                    ? unit with
                    {
                        SkipReason = SmsOptedOutReason,
                    }
                : unit.Channel == CampaignChannel.Sms && proven is not null && !proven.Contains(unit.PhoneE164 ?? "")
                    ? unit with
                    {
                        SkipReason = NoSmsConsentReason,
                    }
                : unit.Channel == CampaignChannel.Email && !hasPostalAddress
                    ? unit with
                    {
                        SkipReason = NoPostalAddressReason,
                    }
                : unit
            ),
        ];
    }

    /// <summary>Si la oficina tiene dirección postal (D-16). Sin repositorio no se puede saber y no se bloquea.</summary>
    public static async Task<bool> OfficeHasPostalAddressAsync(
        Guid tenantId,
        IOfficeFooterRefRepository offices,
        CancellationToken ct
    ) => !string.IsNullOrWhiteSpace((await offices.GetAsync(tenantId, ct))?.PostalAddress);

    // Null = sin repositorio (no se filtra); si no, los teléfonos con prueba.
    private static async Task<IReadOnlySet<string>?> ProvenPhonesAsync(
        Guid tenantId,
        IReadOnlyList<RunRecipientDraft> units,
        IMarketingConsentRepository? consents,
        CancellationToken ct
    )
    {
        if (consents is null)
            return null;
        var phones = units
            .Where(u => u.Channel == CampaignChannel.Sms && u.SkipReason is null && u.PhoneE164 is not null)
            .Select(u => u.PhoneE164!)
            .Distinct(StringComparer.Ordinal)
            .ToList();
        return phones.Count == 0
            ? new HashSet<string>()
            : await consents.ListProvenDestinationsAsync(tenantId, CampaignChannel.Sms, phones, ct);
    }

    // PB-13: también la fuente "Clients", que no pasa por el contacto al armar la audiencia.
    private static async Task<IReadOnlySet<string>> SmsOptedOutPhonesAsync(
        Guid tenantId,
        IReadOnlyList<RunRecipientDraft> units,
        IMarketingConsentRepository? consents,
        CancellationToken ct
    )
    {
        var phones = SmsPhones(units);
        return consents is null || phones.Count == 0
            ? new HashSet<string>()
            : await consents.ListSmsOptedOutDestinationsAsync(tenantId, phones, ct);
    }

    private static List<string> SmsPhones(IReadOnlyList<RunRecipientDraft> units) =>
        units
            .Where(u => u.Channel == CampaignChannel.Sms && u.SkipReason is null && u.PhoneE164 is not null)
            .Select(u => u.PhoneE164!)
            .Distinct(StringComparer.Ordinal)
            .ToList();

    private static async Task<bool> HasPostalAddressAsync(
        Guid tenantId,
        IReadOnlyList<RunRecipientDraft> units,
        IOfficeFooterRefRepository? offices,
        CancellationToken ct
    )
    {
        if (offices is null || !units.Any(u => u.Channel == CampaignChannel.Email && u.SkipReason is null))
            return true;
        return await OfficeHasPostalAddressAsync(tenantId, offices, ct);
    }
}
