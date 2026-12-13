using TaxVision.Campaigns.Application.Unsubscribes;
using TaxVision.Campaigns.Domain.Unsubscribes;

namespace TaxVision.Campaigns.Tests.Fakes;

/// <summary>Bajas del correo de campañas en memoria.</summary>
internal sealed class FakeEmailUnsubscribeRepository : IEmailUnsubscribeRepository
{
    public List<EmailUnsubscribe> Rows { get; } = [];

    public Task<EmailUnsubscribe?> FindByTokenAsync(string token, CancellationToken ct) =>
        Task.FromResult(Rows.Find(r => r.Tokens.Any(t => t.TokenHash == EmailUnsubscribe.HashToken(token))));

    public Task<IReadOnlyList<EmailUnsubscribe>> ListByEmailsAsync(
        Guid tenantId,
        IReadOnlyCollection<string> emails,
        CancellationToken ct
    ) =>
        Task.FromResult<IReadOnlyList<EmailUnsubscribe>>([
            .. Rows.Where(r => r.TenantId == tenantId && emails.Contains(r.Email, StringComparer.OrdinalIgnoreCase)),
        ]);

    public Task AddAsync(EmailUnsubscribe row, CancellationToken ct)
    {
        Rows.Add(row);
        return Task.CompletedTask;
    }
}
