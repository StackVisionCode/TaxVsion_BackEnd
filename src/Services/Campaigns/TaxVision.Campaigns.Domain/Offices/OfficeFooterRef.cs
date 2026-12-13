using BuildingBlocks.Domain;

namespace TaxVision.Campaigns.Domain.Offices;

/// <summary>
/// MAIL-02: nombre y dirección postal de la oficina para el pie obligatorio del correo de campañas (CAN-SPAM).
/// Proyección local del perfil de Tenant (el dueño del dato), ordenada por versión: una menor se ignora.
/// </summary>
public sealed class OfficeFooterRef : ITenantOwned
{
    private OfficeFooterRef() { }

    /// <summary>Solo para el filtro de oficina de EF.</summary>
    public void SetTenant(Guid tenantId) => TenantId = tenantId;

    public Guid TenantId { get; private set; }
    public string? OfficeName { get; private set; }
    public string? PostalAddress { get; private set; }

    /// <summary>D-16: correo de la oficina; va como Reply-To del correo de campañas.</summary>
    public string? ReplyToEmail { get; private set; }
    public long ProfileVersion { get; private set; }
    public DateTime UpdatedAtUtc { get; private set; }

    public static OfficeFooterRef Create(Guid tenantId) => new() { TenantId = tenantId };

    public bool Apply(
        long version,
        string? officeName,
        string? postalAddress,
        DateTime nowUtc,
        string? replyToEmail = null
    )
    {
        if (version < ProfileVersion)
            return false;
        var next = (Limit(officeName, 200), Limit(postalAddress, 500), EmailAddress.Normalize(replyToEmail));
        // La misma versión solo completa lo que faltaba: reanunciar el perfil repara una copia vieja.
        if (version == ProfileVersion && next == (OfficeName, PostalAddress, ReplyToEmail))
            return false;
        (OfficeName, PostalAddress, ReplyToEmail) = next;
        ProfileVersion = version;
        UpdatedAtUtc = nowUtc;
        return true;
    }

    private static string? Limit(string? value, int max) =>
        string.IsNullOrWhiteSpace(value) ? null
        : value.Trim().Length > max ? value.Trim()[..max]
        : value.Trim();
}
