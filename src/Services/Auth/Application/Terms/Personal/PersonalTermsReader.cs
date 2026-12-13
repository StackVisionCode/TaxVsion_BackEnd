using TaxVision.Auth.Application.Abstractions;
using TaxVision.Auth.Domain.Terms;
using TaxVision.Auth.Domain.Users;

namespace TaxVision.Auth.Application.Terms.Personal;

/// <summary>Cómo está una persona con su texto; <see cref="Current"/> es el que se le muestra.</summary>
public sealed record PersonalTermsState(bool Accepted, TermsVersion Current, UserTermsAcceptance? Latest);

/// <summary>F0-18: estado de la aceptación personal. Sin una versión publicada no se le pide nada a nadie.</summary>
public sealed class PersonalTermsReader(IUserTermsAcceptanceRepository acceptances, ITermsVersionRepository versions)
{
    public async Task<PersonalTermsState?> GetAsync(
        Guid tenantId,
        Guid userId,
        UserActorType actorType,
        CancellationToken ct
    ) => (await GetManyAsync(tenantId, [(userId, actorType)], ct)).GetValueOrDefault(userId);

    public async Task<IReadOnlyDictionary<Guid, PersonalTermsState>> GetManyAsync(
        Guid tenantId,
        IReadOnlyCollection<(Guid UserId, UserActorType ActorType)> people,
        CancellationToken ct
    )
    {
        var states = new Dictionary<Guid, PersonalTermsState>();
        foreach (var group in people.GroupBy(person => PersonalTerms.KindFor(person.ActorType)))
        {
            if (group.Key is not { } kind)
                continue;
            var now = DateTime.UtcNow;
            // D-11: basta con la última versión que obliga a aceptar; las editoriales no vuelven a pedir.
            var baseline = await versions.GetAcceptanceBaselineAsync(kind, PersonalTerms.Locale, now, ct);
            if (baseline is null)
                continue;
            var current = await versions.GetCurrentAsync(kind, PersonalTerms.Locale, now, ct) ?? baseline;
            var latest = await acceptances.GetLatestAsync(
                tenantId,
                [.. group.Select(person => person.UserId).Distinct()],
                kind,
                ct
            );
            foreach (var (userId, _) in group)
            {
                var acceptance = latest.GetValueOrDefault(userId);
                var accepted = await TermsAcceptanceRule.CoversAsync(acceptance, baseline, versions, ct);
                states[userId] = new PersonalTermsState(accepted, current, acceptance);
            }
        }
        return states;
    }
}
