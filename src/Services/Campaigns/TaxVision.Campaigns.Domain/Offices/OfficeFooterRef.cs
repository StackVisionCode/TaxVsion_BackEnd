using BuildingBlocks.Domain;

namespace TaxVision.Campaigns.Domain.Offices;

/// <summary>
/// MAIL-02: nombre y dirección postal de la oficina para el pie obligatorio del correo de campañas (CAN-SPAM).
/// Proyección local del perfil de Tenant (el dueño del dato), ordenada por versión: una menor o igual se ignora.
/// </summary>
public sealed class OfficeFooterRef : ITenantOwned
{
    private OfficeFooterRef() { }

    /// <summary>Solo para el filtro de oficina de EF.</summary>
    public void SetTenant(Guid tenantId) => TenantId = tenantId;

    public Guid TenantId { get; private set; }
    public string? OfficeName { get; private set; }
    public string? PostalAddress { get; private set; }
    public long ProfileVersion { get; private set; }
    public DateTime UpdatedAtUtc { get; private set; }

    public static OfficeFooterRef Create(Guid tenantId) => new() { TenantId = tenantId };

    public bool Apply(long version, string? officeName, string? postalAddress, DateTime nowUtc)
    {
        if (version <= ProfileVersion)
            return false;
        OfficeName = Limit(officeName, 200);
        PostalAddress = Limit(postalAddress, 500);
        ProfileVersion = version;
        UpdatedAtUtc = nowUtc;
        return true;
    }

    private static string? Limit(string? value, int max) =>
        string.IsNullOrWhiteSpace(value) ? null
        : value.Trim().Length > max ? value.Trim()[..max]
        : value.Trim();
}
