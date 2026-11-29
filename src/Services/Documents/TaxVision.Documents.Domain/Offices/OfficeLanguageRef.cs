namespace TaxVision.Documents.Domain.Offices;

/// <summary>
/// Proyección local del idioma de la oficina (dueño: Tenant, <c>OfficeProfile.DefaultLanguage</c>), para elegir el
/// del recibo (PRC-03). Solo inglés o español: otro valor o ninguno es inglés. Ordenada por la versión del perfil:
/// una versión igual o menor no cambia nada. Como <c>TenantLogoRef</c>, no es <c>ITenantOwned</c>: se lee y escribe
/// desde consumers, sin tenant ambiental, por TenantId explícito.
/// </summary>
public sealed class OfficeLanguageRef
{
    public const string English = "en";
    public const string Spanish = "es";
    public const int LanguageMaxLength = 8;

    private OfficeLanguageRef() { }

    public Guid TenantId { get; private set; }
    public string Language { get; private set; } = English;
    public long ProfileVersion { get; private set; }
    public DateTime UpdatedAtUtc { get; private set; }

    public static OfficeLanguageRef Create(Guid tenantId, string? language, long profileVersion, DateTime nowUtc) =>
        new()
        {
            TenantId = tenantId,
            Language = Normalize(language),
            ProfileVersion = profileVersion,
            UpdatedAtUtc = nowUtc,
        };

    /// <summary>Aplica el idioma de un perfil más nuevo. Devuelve false si la versión no es mayor (repetido o viejo).</summary>
    public bool Apply(string? language, long profileVersion, DateTime nowUtc)
    {
        if (profileVersion <= ProfileVersion)
            return false;

        Language = Normalize(language);
        ProfileVersion = profileVersion;
        UpdatedAtUtc = nowUtc;
        return true;
    }

    /// <summary>"es", "es-US", "ES" → español; cualquier otro valor o ninguno → inglés.</summary>
    public static string Normalize(string? language) =>
        language is not null && language.Trim().StartsWith(Spanish, StringComparison.OrdinalIgnoreCase)
            ? Spanish
            : English;
}
