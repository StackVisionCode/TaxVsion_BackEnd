using BuildingBlocks.Persistence;
using BuildingBlocks.Platform;
using BuildingBlocks.Results;
using TaxVision.Auth.Application.Abstractions;
using TaxVision.Auth.Domain.TenantDomains;

namespace TaxVision.Auth.Application.TenantDomains.Commands;

/// <summary>
/// Fase A7 — le permite al tenant admin cambiar el subdominio primario ya activo
/// (ej. oficina1.taxoffix.io -&gt; oficina2.taxoffix.io). Solo aplica a
/// DomainType.Subdomain: un custom hostname no se renombra por acá, ver
/// TenantDomain.ChangeSubdomain.
/// </summary>
public sealed record ChangeSubdomainCommand(Guid TenantId, Guid DomainId, string? NewSlug, Guid ActingUserId);

public static class ChangeSubdomainHandler
{
    public static async Task<Result<TenantDomainResponse>> Handle(
        ChangeSubdomainCommand command,
        ITenantDomainRepository domains,
        ITenantSubdomainReservationRepository reservations,
        IReservedSubdomainEntryRepository reservedNames,
        IPlatformSettings platform,
        ITenantResolutionCache resolutionCache,
        IUnitOfWork unitOfWork,
        CancellationToken ct
    )
    {
        var domainResult = await TenantDomainAccessGuard.LoadOwnedAsync(
            domains,
            command.TenantId,
            command.DomainId,
            ct
        );
        if (domainResult.IsFailure)
            return Result.Failure<TenantDomainResponse>(domainResult.Error);

        var slugResult = SubdomainSlug.Create(command.NewSlug);
        if (slugResult.IsFailure)
            return Result.Failure<TenantDomainResponse>(slugResult.Error);

        var slug = slugResult.Value;
        var domain = domainResult.Value;
        var nowUtc = DateTime.UtcNow;

        // Lista extra de la consola; el slug actual de la oficina no se le quita.
        if (slug.Value != domain.SubdomainSlug && await reservedNames.MatchesAsync(slug.Value, ct))
            return Result.Failure<TenantDomainResponse>(SubdomainSlug.Reserved);

        // El slug propio no cuenta como "ya tomado" — lo distingue el agregado (SlugUnchanged).
        if (slug.Value != domain.SubdomainSlug && await domains.SlugExistsAsync(slug.Value, ct))
            return Result.Failure<TenantDomainResponse>(
                new Error("TenantDomain.SlugTaken", "This subdomain is already in use.")
            );

        if (await reservations.GetActiveBySlugAsync(slug.Value, nowUtc, ct) is not null)
            return Result.Failure<TenantDomainResponse>(
                new Error("TenantDomain.SlugReservedTemporarily", "This subdomain is temporarily reserved.")
            );

        var settings = platform.Current;
        var previousHost = domain.SubdomainSlug is null ? null : settings.TenantHost(domain.SubdomainSlug);
        var changeResult = domain.ChangeSubdomain(slug, settings.BaseDomain, command.ActingUserId);
        if (changeResult.IsFailure)
            return Result.Failure<TenantDomainResponse>(changeResult.Error);

        await unitOfWork.SaveChangesAsync(ct);

        // El slug viejo no puede seguir resolviendo a esta oficina mientras dura la cache.
        if (previousHost is not null)
            await resolutionCache.InvalidateAsync(previousHost, ct);
        return Result.Success(TenantDomainResponse.From(domain));
    }
}
