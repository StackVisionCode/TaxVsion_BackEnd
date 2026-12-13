using System.Text.RegularExpressions;
using BuildingBlocks.Results;

namespace TaxVision.Tenant.Domain.Platform;

/// <summary>
/// Agente designado para avisos de copyright (DMCA). Todo es opcional para poder cargarlo por partes;
/// la página pública /dmca solo sale cuando hay nombre, dirección y correo (<see cref="IsComplete"/>).
/// </summary>
public sealed partial record PlatformDmcaAgent
{
    public const int MaxNameLength = 120;
    public const int MaxAddressLength = 300;
    public const int MaxPhoneLength = 30;

    public static PlatformDmcaAgent Empty { get; } = new();

    private PlatformDmcaAgent() { }

    public string? Name { get; private init; }

    /// <summary>Dirección postal en una línea.</summary>
    public string? Address { get; private init; }

    public string? Email { get; private init; }
    public string? Phone { get; private init; }

    public bool IsComplete => Name is not null && Address is not null && Email is not null;

    public static Result<PlatformDmcaAgent> Create(string? name, string? address, string? email, string? phone)
    {
        var cleanName = Clean(name);
        if (cleanName?.Length > MaxNameLength)
            return Invalid("PlatformSettings.DmcaAgentName", $"Agent name must be at most {MaxNameLength} characters.");

        var cleanAddress = Clean(address);
        if (cleanAddress?.Length > MaxAddressLength)
            return Invalid(
                "PlatformSettings.DmcaAgentAddress",
                $"Agent address must be at most {MaxAddressLength} characters."
            );

        var cleanEmail = Clean(email)?.ToLowerInvariant();
        if (
            cleanEmail is not null
            && (cleanEmail.Length > PlatformSettings.MaxEmailLength || !EmailPattern().IsMatch(cleanEmail))
        )
            return Invalid("PlatformSettings.DmcaAgentEmail", "Agent email must be a valid email address.");

        var cleanPhone = Clean(phone);
        if (cleanPhone?.Length > MaxPhoneLength)
            return Invalid(
                "PlatformSettings.DmcaAgentPhone",
                $"Agent phone must be at most {MaxPhoneLength} characters."
            );

        return Result.Success(
            new PlatformDmcaAgent
            {
                Name = cleanName,
                Address = cleanAddress,
                Email = cleanEmail,
                Phone = cleanPhone,
            }
        );
    }

    /// <summary>Rearma el agente desde las columnas guardadas (sin validar otra vez).</summary>
    public static PlatformDmcaAgent FromStored(string? name, string? address, string? email, string? phone) =>
        new()
        {
            Name = name,
            Address = address,
            Email = email,
            Phone = phone,
        };

    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static Result<PlatformDmcaAgent> Invalid(string code, string message) =>
        Result.Failure<PlatformDmcaAgent>(new Error(code, message));

    [GeneratedRegex(@"^[^@\s]+@(?:[a-z0-9](?:[a-z0-9-]{0,61}[a-z0-9])?\.)+[a-z]{2,63}$")]
    private static partial Regex EmailPattern();
}
