using BuildingBlocks.TimeZones;
using TaxVision.Campaigns.Domain.Consent;

namespace TaxVision.Campaigns.Tests.Domain;

/// <summary>
/// F1-04 (CA-03): la franja TCPA se mide en la zona del destinatario (dirección o código de área); un estado partido
/// exige la franja en sus dos zonas y, sin zona, rige la franja de respaldo.
/// </summary>
public sealed class MarketingConsentRulesTests
{
    private static readonly MarketingConsentRules Rules = MarketingConsentRules.Default;

    [Fact]
    public void The_address_state_wins_over_the_area_code()
    {
        // Teléfono de Nueva York, dirección en California.
        var zones = RecipientTimeZones.For("CA", "+12125550100");

        Assert.Equal(["America/Los_Angeles"], zones.Select(z => z.Id));
    }

    [Fact]
    public void Without_address_the_area_code_gives_the_zone_and_a_foreign_number_gives_none()
    {
        Assert.Equal(["America/Chicago"], RecipientTimeZones.For(null, "+13125550100").Select(z => z.Id));
        Assert.Equal(["America/Denver"], RecipientTimeZones.For("Colorado", null).Select(z => z.Id));
        Assert.Empty(RecipientTimeZones.For(null, "+447700900123"));
    }

    [Fact]
    public void A_recipient_in_los_angeles_at_seven_in_the_morning_waits_until_eight()
    {
        // 15:00Z = 10:00 en Nueva York y 7:00 en Los Ángeles.
        var opening = Rules.NextSmsOpening(
            new DateTime(2026, 12, 10, 15, 0, 0, DateTimeKind.Utc),
            RecipientTimeZones.For(null, "+12135550100")
        );

        Assert.Equal(new DateTime(2026, 12, 10, 16, 0, 0, DateTimeKind.Utc), opening);
    }

    [Fact]
    public void A_split_state_waits_until_both_of_its_zones_are_open()
    {
        // Texas (Central y Montaña): a las 8:00 de Chicago (14:00Z) en El Paso son las 7:00 → abre a las 15:00Z.
        var opening = Rules.NextSmsOpening(
            new DateTime(2026, 12, 10, 14, 0, 0, DateTimeKind.Utc),
            RecipientTimeZones.For("TX", null)
        );

        Assert.Equal(new DateTime(2026, 12, 10, 15, 0, 0, DateTimeKind.Utc), opening);
    }

    [Fact]
    public void Unknown_zone_uses_the_fallback_hours_in_eastern_time()
    {
        // 22:00 del Este (03:00Z): espera a las 14:00 del Este del día siguiente (19:00Z).
        var opening = Rules.NextSmsOpening(
            new DateTime(2026, 12, 11, 3, 0, 0, DateTimeKind.Utc),
            Array.Empty<ResolvedTimeZone>()
        );

        Assert.Equal(new DateTime(2026, 12, 11, 19, 0, 0, DateTimeKind.Utc), opening);
    }

    [Fact]
    public void The_office_window_only_narrows_and_applies_in_the_recipient_zone()
    {
        // La oficina eligió 10:00–18:00; a las 9:00 de Chicago (15:00Z) espera a las 10:00 de Chicago.
        var opening = Rules.NextSmsOpening(
            new DateTime(2026, 12, 10, 15, 0, 0, DateTimeKind.Utc),
            RecipientTimeZones.For("IL", null),
            new TimeOnly(10, 0),
            new TimeOnly(18, 0)
        );

        Assert.Equal(new DateTime(2026, 12, 10, 16, 0, 0, DateTimeKind.Utc), opening);
    }
}
