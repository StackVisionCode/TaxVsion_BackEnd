using BuildingBlocks.Domain;
using BuildingBlocks.Results;
using TaxVision.Auth.Domain.Users;

namespace TaxVision.Auth.Domain.Terms;

/// <summary>Desde dónde se aceptó. Lo toma el servidor, nunca el cuerpo de la petición.</summary>
public sealed record UserTermsEvidence(string? IpAddress, string? UserAgent, string? DeviceName, Guid SessionId);

/// <summary>
/// F0-18 (D-23): prueba de que una persona aceptó SU texto (personal o portal). Solo se agrega: la base rechaza
/// cambios y borrados, salvo el plazo de CP-19. Nunca cuenta como aceptación de la oficina.
/// </summary>
public sealed class UserTermsAcceptance : TenantEntity
{
    public const int VersionMaxLength = 64;
    public const int LocaleMaxLength = 16;
    public const int IpAddressMaxLength = 45;
    public const int UserAgentMaxLength = 512;
    public const int DeviceNameMaxLength = 100;

    private UserTermsAcceptance() { }

    [UserReference(UserReferenceKind.Provenance, Note = "Aceptación legal del texto personal.")]
    public Guid UserId { get; private set; }

    /// <summary>Rol con el que aceptó.</summary>
    public UserActorType ActorType { get; private set; }
    public TermsKind Kind { get; private set; }
    public Guid TermsVersionId { get; private set; }
    public string TermsVersion { get; private set; } = default!;
    public string ContentHash { get; private set; } = default!;
    public string Locale { get; private set; } = default!;
    public DateTime AcceptedAtUtc { get; private set; }
    public Guid SessionId { get; private set; }
    public string? AcceptedFromIp { get; private set; }
    public string? UserAgent { get; private set; }
    public string? DeviceName { get; private set; }

    /// <summary>CP-19: cuándo se purgó la oficina; vencido el plazo, pierde IP, navegador y equipo.</summary>
    public DateTime? TenantPurgedAtUtc { get; private set; }

    public static Result<UserTermsAcceptance> Accept(
        Guid tenantId,
        Guid userId,
        UserActorType actorType,
        TermsVersion version,
        UserTermsEvidence evidence,
        DateTime nowUtc
    )
    {
        if (PersonalTerms.KindFor(actorType) != version.Kind)
            return Result.Failure<UserTermsAcceptance>(PersonalTerms.NotYours);
        // Sin huella no hay prueba de qué texto se leyó.
        if (version.ContentHash is null)
            return Result.Failure<UserTermsAcceptance>(PersonalTerms.WithoutHash);

        var acceptance = new UserTermsAcceptance
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            ActorType = actorType,
            Kind = version.Kind,
            TermsVersionId = version.Id,
            TermsVersion = version.Version,
            ContentHash = version.ContentHash,
            Locale = version.Locale,
            AcceptedAtUtc = nowUtc,
            SessionId = evidence.SessionId,
            AcceptedFromIp = Truncate(evidence.IpAddress, IpAddressMaxLength),
            UserAgent = Truncate(evidence.UserAgent, UserAgentMaxLength),
            DeviceName = Truncate(evidence.DeviceName, DeviceNameMaxLength),
        };
        acceptance.SetTenant(tenantId);
        return Result.Success(acceptance);
    }

    private static string? Truncate(string? value, int maxLength) =>
        value is null || value.Length <= maxLength ? value : value[..maxLength];
}
