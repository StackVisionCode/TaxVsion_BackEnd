using BuildingBlocks.Domain;
using BuildingBlocks.Results;
using TaxVision.Tenant.Domain.Enums;
using TaxVision.Tenant.Domain.ValueObjects;

namespace TaxVision.Tenant.Domain.Brands;

/// <summary>
/// Identidad visual de un tenant para UNA superficie (CRM, portal, etc.). Raíz del agregado: dueña
/// de sus colores y assets, que solo se tocan a través de sus métodos. Reemplaza las 10 columnas de
/// branding sueltas de la tabla <c>Tenants</c> — el modelo crece por FILAS (un color / asset nuevo
/// es una fila), no por columnas (una migración de esquema).
///
/// <para>La cascada de defaults (token del tenant → marca del sistema → constante compilada) NO vive
/// aquí: el agregado guarda solo lo que el tenant personalizó. La resolución al default la hace la
/// capa Application al leer, combinando esta marca con la del tenant de plataforma.</para>
/// </summary>
public sealed class TenantBrand : TenantEntity
{
    /// <summary>500KB — mismo valor que el modelo viejo (<c>Tenant.MaxLogoSizeBytes</c>) y que
    /// <c>CloudStorageOptions.BrandingPolicy()</c>. Son tres validaciones independientes del mismo
    /// invariante de negocio; hay que mantenerlas en sync (consolidarlas es trabajo de otra fase).</summary>
    public const long MaxAssetSizeBytes = 500L * 1024;

    private static readonly HashSet<string> AllowedAssetContentTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "image/png",
        "image/jpeg",
        "image/svg+xml",
    };

    private readonly List<TenantBrandColor> _colors = [];
    private readonly List<TenantBrandAsset> _assets = [];

    private TenantBrand() { }

    public BrandSurface Surface { get; private set; }
    public DateTime CreatedAtUtc { get; private set; }
    public DateTime UpdatedAtUtc { get; private set; }

    // Token de concurrencia: Touch() modifica la raíz, así que todo cambio de un hijo lo verifica.
    public byte[] RowVersion { get; private set; } = [];

    public IReadOnlyCollection<TenantBrandColor> Colors => _colors.AsReadOnly();
    public IReadOnlyCollection<TenantBrandAsset> Assets => _assets.AsReadOnly();

    public static TenantBrand Create(Guid tenantId, BrandSurface surface, DateTime nowUtc)
    {
        var brand = new TenantBrand
        {
            Id = Guid.NewGuid(),
            Surface = surface,
            CreatedAtUtc = nowUtc,
            UpdatedAtUtc = nowUtc,
        };
        brand.SetTenant(tenantId);
        return brand;
    }

    // ----- Colores -----

    /// <summary>Fija (crea o actualiza) el color de un token. Valida el hex antes de tocar nada.</summary>
    public Result SetColor(BrandColorToken token, string hex, DateTime nowUtc)
    {
        var color = HexColor.Create(hex);
        if (color.IsFailure)
            return Result.Failure(color.Error);

        var existing = FindColor(token);
        if (existing is null)
            _colors.Add(TenantBrandColor.Create(TenantId, Id, token, color.Value, nowUtc));
        else
            existing.Update(color.Value, nowUtc);

        Touch(nowUtc);
        return Result.Success();
    }

    /// <summary>Quita un color para que vuelva al default. Idempotente: no falla si no estaba.</summary>
    public void RemoveColor(BrandColorToken token, DateTime nowUtc)
    {
        var existing = FindColor(token);
        if (existing is null)
            return;

        _colors.Remove(existing);
        Touch(nowUtc);
    }

    /// <summary>Vuelve la superficie entera al default del sistema (quita todos los colores).</summary>
    public void ResetColors(DateTime nowUtc)
    {
        if (_colors.Count == 0)
            return;

        _colors.Clear();
        Touch(nowUtc);
    }

    // ----- Assets (logo / favicon) -----

    /// <summary>Registra un upload en curso con los metadatos DECLARADOS por el cliente. Queda en
    /// <see cref="BrandAssetStatus.Pending"/> hasta que CloudStorage confirme el escaneo antivirus; el
    /// confirmado anterior sigue vigente hasta entonces.</summary>
    public Result SetAssetPending(
        BrandAssetKey key,
        Guid fileId,
        string contentType,
        long sizeBytes,
        int? width,
        int? height,
        DateTime nowUtc
    )
    {
        var validation = ValidateAsset(fileId, contentType, sizeBytes);
        if (validation.IsFailure)
            return validation;
        var emailRule = ValidateEmailSurfaceAsset(key, contentType);
        if (emailRule.IsFailure)
            return emailRule;

        var existing = FindAsset(key, BrandAssetStatus.Pending);
        if (existing is null)
            _assets.Add(
                TenantBrandAsset.CreatePending(TenantId, Id, key, fileId, contentType, sizeBytes, width, height, nowUtc)
            );
        else
            existing.MarkPending(fileId, contentType, sizeBytes, width, height, nowUtc);

        Touch(nowUtc);
        return Result.Success();
    }

    /// <summary>Confirma un asset ya escaneado. Solo actúa si el <paramref name="fileId"/> coincide
    /// con el pendiente: si el tenant ya reemplazó el asset, este resultado llega tarde y se ignora
    /// (idempotente ante replays del evento de escaneo).</summary>
    public Result ConfirmAsset(
        BrandAssetKey key,
        Guid fileId,
        string contentType,
        long sizeBytes,
        int? width,
        int? height,
        DateTime confirmedAtUtc
    )
    {
        var validation = ValidateAsset(fileId, contentType, sizeBytes);
        if (validation.IsFailure)
            return validation;

        var existing = FindAsset(key, fileId);
        if (existing is null)
            return Result.Success();

        // El nuevo ya está aceptado: recién ahora se suelta el anterior.
        if (FindAsset(key, BrandAssetStatus.Confirmed) is { } previous && previous != existing)
            _assets.Remove(previous);
        existing.Confirm(contentType, sizeBytes, width, height, confirmedAtUtc);
        Touch(confirmedAtUtc);
        return Result.Success();
    }

    /// <summary>Descarta un upload que CloudStorage rechazó (infectado / bloqueado), solo si el
    /// fileId pendiente coincide (si ya se reemplazó, no pisa el asset nuevo). Idempotente: devuelve
    /// true solo si de verdad lo quitó.</summary>
    public bool DiscardPendingAsset(BrandAssetKey key, Guid fileId, DateTime nowUtc)
    {
        var existing = FindAsset(key, fileId);
        if (existing is not { Status: BrandAssetStatus.Pending })
            return false;

        _assets.Remove(existing);
        Touch(nowUtc);
        return true;
    }

    /// <summary>Quita el asset si su fileId coincide, en cualquier estado: un archivo rechazado por el
    /// escaneo no se sirve aunque ya figure confirmado. Devuelve true solo si lo quitó.</summary>
    public bool RevokeAsset(BrandAssetKey key, Guid fileId, DateTime nowUtc)
    {
        var existing = FindAsset(key, fileId);
        if (existing is null)
            return false;

        _assets.Remove(existing);
        Touch(nowUtc);
        return true;
    }

    /// <summary>La superficie tiene un asset aceptado que se puede mostrar.</summary>
    public bool HasConfirmedAsset(BrandAssetKey key) => FindAsset(key, BrandAssetStatus.Confirmed) is not null;

    /// <summary>Elimina un asset, también el que esté en proceso. Idempotente: no falla si no estaba.</summary>
    public void RemoveAsset(BrandAssetKey key, DateTime nowUtc)
    {
        if (_assets.RemoveAll(asset => asset.Key == key) > 0)
            Touch(nowUtc);
    }

    // ----- Internos (sin LINQ: guardrail #4) -----

    private TenantBrandColor? FindColor(BrandColorToken token)
    {
        foreach (var color in _colors)
        {
            if (color.Token == token)
                return color;
        }

        return null;
    }

    private TenantBrandAsset? FindAsset(BrandAssetKey key, BrandAssetStatus status) =>
        _assets.Find(asset => asset.Key == key && asset.Status == status);

    private TenantBrandAsset? FindAsset(BrandAssetKey key, Guid fileId) =>
        _assets.Find(asset => asset.Key == key && asset.FileId == fileId);

    /// <summary>SCR-PB: el correo no muestra SVG ni usa favicon; la superficie <c>Email</c> solo admite el logo PNG o JPEG.</summary>
    private Result ValidateEmailSurfaceAsset(BrandAssetKey key, string contentType) =>
        Surface == BrandSurface.Email
        && (key != BrandAssetKey.Logo || contentType.Equals("image/svg+xml", StringComparison.OrdinalIgnoreCase))
            ? Result.Failure(
                new Error(
                    "TenantBrand.Asset.EmailSurface",
                    "The email logo must be a PNG or JPEG image; email has no favicon."
                )
            )
            : Result.Success();

    private static Result ValidateAsset(Guid fileId, string contentType, long sizeBytes)
    {
        if (fileId == Guid.Empty)
            return Result.Failure(new Error("TenantBrand.Asset.FileId", "FileId is required."));

        if (string.IsNullOrWhiteSpace(contentType) || !AllowedAssetContentTypes.Contains(contentType))
        {
            return Result.Failure(
                new Error(
                    "TenantBrand.Asset.ContentType",
                    "Asset content type must be image/png, image/jpeg, or image/svg+xml."
                )
            );
        }

        if (sizeBytes <= 0 || sizeBytes > MaxAssetSizeBytes)
        {
            return Result.Failure(
                new Error("TenantBrand.Asset.SizeBytes", $"Asset size must be between 1 and {MaxAssetSizeBytes} bytes.")
            );
        }

        return Result.Success();
    }

    private void Touch(DateTime nowUtc) => UpdatedAtUtc = nowUtc;
}
