using TaxVision.Campaigns.Domain.Unsubscribes;

namespace TaxVision.Campaigns.Application.Unsubscribes;

/// <summary>
/// MAIL-02: una fila de baja por destinatario de correo de la oficina (se crea la primera vez). CA-23: cada envío lleva
/// un token nuevo y solo se guarda su hash; los enviados antes siguen sirviendo. Se guarda en la misma transacción que
/// el run, antes de publicar.
/// </summary>
public static class UnsubscribeTokens
{
    public static async Task<IReadOnlyDictionary<string, string>> EnsureAsync(
        Guid tenantId,
        IReadOnlyCollection<string> emails,
        IEmailUnsubscribeRepository unsubscribes,
        DateTime nowUtc,
        CancellationToken ct
    )
    {
        var tokens = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (emails.Count == 0)
            return tokens;

        foreach (var row in await unsubscribes.ListByEmailsAsync(tenantId, emails, ct))
            tokens[row.Email] = row.IssueToken(nowUtc);
        foreach (var email in emails.Where(e => !tokens.ContainsKey(e)))
        {
            var issued = EmailUnsubscribe.Issue(tenantId, email, customerId: null, nowUtc);
            if (issued.IsFailure)
                continue;
            await unsubscribes.AddAsync(issued.Value, ct);
            tokens[issued.Value.Email] = issued.Value.IssueToken(nowUtc);
        }
        return tokens;
    }
}
