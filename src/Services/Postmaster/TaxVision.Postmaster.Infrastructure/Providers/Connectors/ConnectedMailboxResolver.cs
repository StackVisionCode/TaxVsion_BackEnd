using TaxVision.Postmaster.Application.Abstractions;
using TaxVision.Postmaster.Application.Providers;

namespace TaxVision.Postmaster.Infrastructure.Providers.Connectors;

/// <summary>
/// Consulta únicamente la proyección local <c>ConnectedMailbox</c> (D3 §4.3) — nunca llama a
/// Connectors por red en esta resolución, mismo criterio que <c>ProviderResolver</c> con
/// <c>ITenantEmailProviderRepository</c>.
/// </summary>
public sealed class ConnectedMailboxResolver(IConnectedMailboxRepository accounts) : IConnectedMailboxResolver
{
    /// <summary>
    /// SCR-PC: el buzón de envío elegido por la oficina; si eligió uno y ya no está activo, no se cambia a otro en
    /// silencio (sale por el sistema). Sin elección, el de oficina conectado más recientemente, como antes.
    /// </summary>
    public async Task<MailboxResolveResult> ResolveAsync(Guid tenantId, CancellationToken ct)
    {
        var office = await accounts.ListOfficeMailboxesAsync(tenantId, ct);
        var chosen = office.FirstOrDefault(a => a.IsDefaultSender);
        if (chosen is { IsActive: false })
            return new MailboxResolveResult(
                MailboxResolutionStatus.DefaultMailboxMissing,
                Provider: null,
                Reason: "The office's sending mailbox is no longer connected."
            );

        var account = chosen ?? office.Where(a => a.IsActive).MaxBy(a => a.ConnectedAtUtc);
        if (account is null)
            return new MailboxResolveResult(
                MailboxResolutionStatus.ProviderNotConfigured,
                Provider: null,
                Reason: "No active mailbox connected for this tenant."
            );

        return new MailboxResolveResult(
            MailboxResolutionStatus.Resolved,
            new ResolvedMailbox(account.AccountId, account.ProviderCode, account.FromAddress, FromDisplayName: null),
            Reason: null
        );
    }

    /// <summary>
    /// <see cref="IConnectedMailboxRepository.GetByAccountIdAsync"/> ya filtra por
    /// <c>TenantId</c>+<c>AccountId</c> juntos — una cuenta de otro tenant o inexistente vuelve
    /// <see langword="null"/> sin distinción, mismo criterio de "no reveles si existe" que el resto
    /// del repo aplica en lookups cross-tenant. <c>IsActive</c> se valida acá porque el repo la trae
    /// tal cual esté (a diferencia de <see cref="ResolveAsync"/>, que ya filtra activas en la query).
    /// </summary>
    public async Task<MailboxResolveResult> ResolveByAccountIdAsync(Guid tenantId, Guid accountId, CancellationToken ct)
    {
        var account = await accounts.GetByAccountIdAsync(tenantId, accountId, ct);
        if (account is null || !account.IsActive)
            return new MailboxResolveResult(
                MailboxResolutionStatus.ProviderNotConfigured,
                Provider: null,
                Reason: "The selected account is not connected or is not active for this tenant."
            );

        return new MailboxResolveResult(
            MailboxResolutionStatus.Resolved,
            new ResolvedMailbox(account.AccountId, account.ProviderCode, account.FromAddress, FromDisplayName: null),
            Reason: null
        );
    }
}
