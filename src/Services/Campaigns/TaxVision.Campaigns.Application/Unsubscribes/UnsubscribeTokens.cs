using TaxVision.Campaigns.Domain.Unsubscribes;

namespace TaxVision.Campaigns.Application.Unsubscribes;

/// <summary>
/// MAIL-02: un token de baja estable por destinatario de correo de la oficina (se crea la primera vez y se reutiliza
/// en cada campaña). Se guarda en la misma transacción que el run, antes de publicar.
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
            tokens[row.Email] = row.Token;
        foreach (var email in emails.Where(e => !tokens.ContainsKey(e)))
        {
            var issued = EmailUnsubscribe.Issue(tenantId, email, customerId: null, nowUtc);
            if (issued.IsFailure)
                continue;
            await unsubscribes.AddAsync(issued.Value, ct);
            tokens[issued.Value.Email] = issued.Value.Token;
        }
        return tokens;
    }
}
