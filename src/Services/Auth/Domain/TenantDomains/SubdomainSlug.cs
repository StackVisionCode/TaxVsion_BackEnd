using System.Text.RegularExpressions;
using BuildingBlocks.Results;
using BuildingBlocks.Tenancy;

namespace TaxVision.Auth.Domain.TenantDomains;

/// <summary>
/// Slug de subdominio de una oficina (ej. "oficina1" en oficina1.taxoffix.io).
/// Valida formato de etiqueta DNS y rechaza los nombres reservados (<see cref="ReservedSubdomainNames"/>).
/// La unicidad (contra otros tenants) y la lista extra de la consola se revisan fuera de este VO.
/// </summary>
public sealed record SubdomainSlug
{
    public static readonly Error Reserved = new(
        "TenantDomain.SlugReserved",
        "This subdomain is reserved and cannot be used."
    );

    // Etiqueta DNS: minúsculas/dígitos/guiones, sin guion inicial/final, 3-63 chars.
    private static readonly Regex DnsLabel = new(
        @"^[a-z0-9]([a-z0-9-]{1,61}[a-z0-9])?$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant
    );

    private SubdomainSlug(string value) => Value = value;

    public string Value { get; }

    /// <summary>Slug nuevo (registro, renombre, reserva): forma estricta + lista reservada.</summary>
    public static Result<SubdomainSlug> Create(string? value)
    {
        var format = ValidateFormat(value);
        if (format.IsFailure)
            return format;

        var normalized = format.Value.Value;
        if (!char.IsAsciiLetterLower(normalized[0]))
            return Result.Failure<SubdomainSlug>(
                new Error("TenantDomain.SlugInvalid", "Subdomain must start with a letter.")
            );

        if (normalized.Contains("--", StringComparison.Ordinal))
            return Result.Failure<SubdomainSlug>(
                new Error("TenantDomain.SlugInvalid", "Subdomain cannot contain two hyphens in a row.")
            );

        return ReservedSubdomainNames.IsReserved(normalized) ? Result.Failure<SubdomainSlug>(Reserved) : format;
    }

    /// <summary>Slug ya aceptado antes (datos existentes): solo la forma DNS, sin la lista nueva.</summary>
    public static Result<SubdomainSlug> FromAccepted(string? value) => ValidateFormat(value);

    private static Result<SubdomainSlug> ValidateFormat(string? value)
    {
        var normalized = value?.Trim().ToLowerInvariant() ?? string.Empty;

        if (normalized.Length is < 3 or > 63)
        {
            return Result.Failure<SubdomainSlug>(
                new Error("TenantDomain.SlugLength", "Subdomain must be between 3 and 63 characters.")
            );
        }

        if (normalized.StartsWith("xn--", StringComparison.Ordinal))
        {
            return Result.Failure<SubdomainSlug>(
                new Error("TenantDomain.SlugInvalid", "Subdomain cannot use the punycode prefix 'xn--'.")
            );
        }

        if (!DnsLabel.IsMatch(normalized))
        {
            return Result.Failure<SubdomainSlug>(
                new Error(
                    "TenantDomain.SlugInvalid",
                    "Subdomain must contain only lowercase letters, digits and hyphens, "
                        + "and cannot start or end with a hyphen."
                )
            );
        }

        return Result.Success(new SubdomainSlug(normalized));
    }
}
