namespace BuildingBlocks.Platform;

/// <summary>
/// Contacto público de la plataforma: correo general, teléfono (E.164) y dirección postal. Todo opcional;
/// lo publica Tenant junto con <see cref="PlatformSettingsSnapshot"/>.
/// </summary>
public sealed record PlatformContactInfo(string? ContactEmail, string? Phone, PlatformPostalAddress? Address)
{
    public static PlatformContactInfo Empty { get; } = new(null, null, null);

    /// <summary>Teléfono para mostrar: "(728) 215-0020" si es de EE. UU.; si no, el E.164 tal cual.</summary>
    public string? PhoneDisplay =>
        Phone is { Length: 12 } us && us.StartsWith("+1", StringComparison.Ordinal)
            ? $"({us[2..5]}) {us[5..8]}-{us[8..]}"
            : Phone;
}

/// <summary>Dirección postal de la plataforma.</summary>
public sealed record PlatformPostalAddress(
    string Line1,
    string? Line2,
    string City,
    string State,
    string PostalCode,
    string Country
)
{
    /// <summary>Calle y suite en una línea ("7901 4th St N, Suite 300").</summary>
    public string Street => string.IsNullOrWhiteSpace(Line2) ? Line1 : $"{Line1}, {Line2}";

    /// <summary>Todo en una línea, para pies y recibos.</summary>
    public string SingleLine => $"{Street}, {City}, {State} {PostalCode}, {Country}";
}
