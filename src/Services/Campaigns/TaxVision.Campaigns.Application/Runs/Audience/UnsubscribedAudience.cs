using TaxVision.Campaigns.Application.Unsubscribes;
using TaxVision.Campaigns.Domain.Campaigns;
using TaxVision.Campaigns.Domain.Runs;

namespace TaxVision.Campaigns.Application.Runs.Audience;

/// <summary>
/// MAIL-02: quien se dio de baja del correo de campañas queda fuera de la unidad Email con motivo <c>unsubscribed</c>
/// (la exclusión se ve en el run). Los demás canales no cambian.
/// </summary>
public static class UnsubscribedAudience
{
    public const string Reason = "unsubscribed";

    /// <summary>Consulta las bajas de los correos de las unidades y las marca. Sin repositorio, no cambia nada.</summary>
    public static async Task<IReadOnlyList<RunRecipientDraft>> ExcludeAsync(
        Guid tenantId,
        IReadOnlyList<RunRecipientDraft> units,
        IEmailUnsubscribeRepository? unsubscribes,
        CancellationToken ct
    )
    {
        var emails = EmailsToCheck(units);
        if (unsubscribes is null || emails.Count == 0)
            return units;
        var rows = await unsubscribes.ListByEmailsAsync(tenantId, emails, ct);
        var unsubscribed = rows.Where(r => r.IsUnsubscribed)
            .Select(r => r.Email)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        return Apply(units, unsubscribed);
    }

    public static IReadOnlyList<RunRecipientDraft> Apply(
        IReadOnlyList<RunRecipientDraft> units,
        IReadOnlySet<string> unsubscribedEmails
    ) =>
        unsubscribedEmails.Count == 0
            ? units
            :
            [
                .. units.Select(unit =>
                    IsUnsubscribed(unit, unsubscribedEmails) ? unit with { SkipReason = Reason } : unit
                ),
            ];

    /// <summary>Los correos de las unidades Email que todavía se enviarían (para consultar sus bajas de una vez).</summary>
    public static IReadOnlyCollection<string> EmailsToCheck(IReadOnlyList<RunRecipientDraft> units) =>
        [
            .. units
                .Where(u => u.Channel == CampaignChannel.Email && u.SkipReason is null && u.Email is not null)
                .Select(u => u.Email!)
                .Distinct(StringComparer.OrdinalIgnoreCase),
        ];

    private static bool IsUnsubscribed(RunRecipientDraft unit, IReadOnlySet<string> unsubscribed) =>
        unit.Channel == CampaignChannel.Email
        && unit.SkipReason is null
        && unit.Email is not null
        && unsubscribed.Contains(unit.Email);
}
