using BuildingBlocks.Domain;
using BuildingBlocks.Results;

namespace TaxVision.FinancialInsights.Domain.Imports;

/// <summary>
/// Categoría que la oficina añade al catálogo para clasificar a mano. La IA no la usa. No se borra: se archiva,
/// y los movimientos que la tienen la siguen mostrando.
/// </summary>
public sealed class OfficeCategory : AggregateRoot, ITenantOwned
{
    public const int MinNameLength = 2;
    public const int MaxNameLength = 40;
    private const string AllowedSymbols = " &/-'.()";

    private OfficeCategory() { }

    public string Name { get; private set; } = string.Empty;

    /// <summary>En mayúsculas: una oficina no repite nombre aunque cambie las mayúsculas.</summary>
    public string NormalizedName { get; private set; } = string.Empty;

    public DateTime CreatedAtUtc { get; private set; }

    [UserReference(UserReferenceKind.Provenance)]
    public Guid CreatedBy { get; private set; }

    public DateTime? ArchivedAtUtc { get; private set; }

    [UserReference(UserReferenceKind.Provenance)]
    public Guid? ArchivedBy { get; private set; }

    public bool IsActive => ArchivedAtUtc is null;

    public static Result<OfficeCategory> Create(Guid tenantId, string? name, Guid userId, DateTime nowUtc)
    {
        if (tenantId == Guid.Empty)
            return Result.Failure<OfficeCategory>(FinancialInsightsErrors.TenantRequired);
        if (userId == Guid.Empty)
            return Result.Failure<OfficeCategory>(FinancialInsightsErrors.MovementEditorRequired);
        var cleaned = CleanName(name);
        if (cleaned.IsFailure)
            return Result.Failure<OfficeCategory>(cleaned.Error);

        var category = new OfficeCategory
        {
            Id = Guid.NewGuid(),
            Name = cleaned.Value,
            NormalizedName = Key(cleaned.Value),
            CreatedAtUtc = nowUtc,
            CreatedBy = userId,
        };
        category.SetTenant(tenantId);
        return Result.Success(category);
    }

    /// <summary>Nombre sin espacios de más. No vale uno del catálogo ni un texto que ya se lee como uno.</summary>
    public static Result<string> CleanName(string? name)
    {
        var text = string.Join(' ', (name ?? string.Empty).Split(' ', StringSplitOptions.RemoveEmptyEntries));
        if (
            text.Length is < MinNameLength or > MaxNameLength
            || !char.IsLetterOrDigit(text[0])
            || !text.All(c => char.IsLetterOrDigit(c) || AllowedSymbols.Contains(c))
        )
            return Result.Failure<string>(FinancialInsightsErrors.CategoryInvalidName);
        return MovementCategories.IsKnown(text)
            ? Result.Failure<string>(FinancialInsightsErrors.CategoryReserved)
            : Result.Success(text);
    }

    public static string Key(string name) => name.Trim().ToUpperInvariant();

    /// <summary><c>false</c> si ya estaba archivada.</summary>
    public bool Archive(Guid userId, DateTime nowUtc)
    {
        if (!IsActive)
            return false;
        ArchivedAtUtc = nowUtc;
        ArchivedBy = userId;
        return true;
    }

    /// <summary>Crear de nuevo una categoría archivada la recupera, con el nombre tal como se escribe ahora.</summary>
    public void Restore(string name)
    {
        Name = name;
        ArchivedAtUtc = null;
        ArchivedBy = null;
    }

    public new Result SetTenant(Guid tenantId)
    {
        var allowed = TenantGuard.CanAssign(TenantId, tenantId);
        if (allowed.IsSuccess)
            base.SetTenant(tenantId);
        return allowed;
    }

    void ITenantOwned.SetTenant(Guid tenantId) => SetTenant(tenantId);
}
