using System.Security.Cryptography;
using System.Text.RegularExpressions;
using BuildingBlocks.Domain;
using BuildingBlocks.Results;

namespace TaxVision.Notification.Domain.Pushing;

/// <summary>Lo que escribe el operador. Una clave vacía conserva la guardada.</summary>
public sealed record AppleCallPushInput(
    bool Enabled,
    string? KeyId,
    string? TeamId,
    string? BundleId,
    bool UseSandbox,
    string? PrivateKey
)
{
    // Wolverine escribe el mensaje en el log si el handler falla: la clave nunca debe salir ahí.
    public override string ToString() => $"AppleCallPushInput {{ KeyId = {KeyId}, Enabled = {Enabled} }}";
}

/// <summary>
/// Clave de Apple para que suene la llamada en iPhone. Hay una sola, la edita la consola y el .p8 se guarda cifrado.
/// </summary>
public sealed partial class AppleCallPushAccount : BaseEntity
{
    /// <summary>Id fijo: la llave primaria impide una segunda fila.</summary>
    public static readonly Guid SingletonId = new("a99c0f1e-0c0a-4b5e-9d5d-7a11ca11a991");
    public const int MaxKeyLength = 1000;
    public const int MaxBundleIdLength = 150;

    private AppleCallPushAccount() { }

    public bool Enabled { get; private set; }
    public string KeyId { get; private set; } = default!;
    public string TeamId { get; private set; } = default!;
    public string BundleId { get; private set; } = default!;

    /// <summary>True solo para apps instaladas desde Xcode; TestFlight y App Store usan producción.</summary>
    public bool UseSandbox { get; private set; }

    /// <summary>Contenido del .p8, cifrado.</summary>
    public string ProtectedKey { get; private set; } = default!;
    public long Version { get; private set; }
    public DateTime UpdatedAtUtc { get; private set; }

    [UserReference(UserReferenceKind.Provenance, Note = "Operador del último cambio.")]
    public Guid UpdatedByUserId { get; private set; }

    public byte[] RowVersion { get; private set; } = [];

    /// <summary>Valida y limpia los datos sin tocar el agregado.</summary>
    public static Result<AppleCallPushInput> Validate(AppleCallPushAccount? existing, AppleCallPushInput input)
    {
        var clean = input with
        {
            KeyId = input.KeyId?.Trim(),
            TeamId = input.TeamId?.Trim(),
            BundleId = input.BundleId?.Trim(),
            PrivateKey = string.IsNullOrWhiteSpace(input.PrivateKey) ? null : input.PrivateKey.Trim(),
        };
        if (!AppleId().IsMatch(clean.KeyId ?? string.Empty))
            return Result.Failure<AppleCallPushInput>(AppleCallPushErrors.FieldInvalid("keyId"));
        if (!AppleId().IsMatch(clean.TeamId ?? string.Empty))
            return Result.Failure<AppleCallPushInput>(AppleCallPushErrors.FieldInvalid("teamId"));
        if (clean.BundleId is null || clean.BundleId.Length > MaxBundleIdLength || !Bundle().IsMatch(clean.BundleId))
            return Result.Failure<AppleCallPushInput>(AppleCallPushErrors.FieldInvalid("bundleId"));
        if (clean.PrivateKey is null && existing is null)
            return Result.Failure<AppleCallPushInput>(AppleCallPushErrors.KeyRequired);
        if (clean.PrivateKey is not null && !IsAppleKey(clean.PrivateKey))
            return Result.Failure<AppleCallPushInput>(AppleCallPushErrors.FieldInvalid("privateKey"));
        return Result.Success(clean);
    }

    /// <summary>Con datos ya validados. Sin cambios reales no sube la versión.</summary>
    public static AppleCallPushAccount Configure(
        AppleCallPushAccount? existing,
        AppleCallPushInput valid,
        Func<string, string> protect,
        Guid actorUserId,
        DateTime nowUtc
    )
    {
        if (existing is not null && existing.Enabled == valid.Enabled && !existing.ChangesCredentials(valid))
            return existing;

        var account = existing ?? new AppleCallPushAccount { Id = SingletonId };
        account.Enabled = valid.Enabled;
        account.KeyId = valid.KeyId!;
        account.TeamId = valid.TeamId!;
        account.BundleId = valid.BundleId!;
        account.UseSandbox = valid.UseSandbox;
        if (valid.PrivateKey is not null)
            account.ProtectedKey = protect(valid.PrivateKey);
        account.Version++;
        account.UpdatedAtUtc = nowUtc;
        account.UpdatedByUserId = actorUserId;
        return account;
    }

    public bool ChangesCredentials(AppleCallPushInput valid) =>
        valid.PrivateKey is not null
        || KeyId != valid.KeyId
        || TeamId != valid.TeamId
        || BundleId != valid.BundleId
        || UseSandbox != valid.UseSandbox;

    // Apple firma con una clave P-256 en PKCS#8.
    private static bool IsAppleKey(string pem)
    {
        if (pem.Length > MaxKeyLength || !pem.StartsWith("-----BEGIN PRIVATE KEY-----", StringComparison.Ordinal))
            return false;
        try
        {
            using var key = ECDsa.Create();
            key.ImportFromPem(pem);
            return key.KeySize == 256;
        }
        catch (Exception ex) when (ex is ArgumentException or CryptographicException)
        {
            return false;
        }
    }

    [GeneratedRegex("^[A-Z0-9]{10}\\z")]
    private static partial Regex AppleId();

    [GeneratedRegex("^[A-Za-z0-9-]+(\\.[A-Za-z0-9-]+)+\\z")]
    private static partial Regex Bundle();
}

public static class AppleCallPushErrors
{
    public static readonly Error ActorRequired = new("ApplePush.ActorRequired", "Actor user id is required.");

    public static readonly Error KeyRequired = new("ApplePush.KeyRequired", "Upload the .p8 key file from Apple.");

    public static readonly Error KeyUnreadable = new(
        "ApplePush.KeyRequired",
        "The saved key can't be read anymore. Upload the .p8 key file again."
    );

    public static readonly Error Unreachable = new(
        "ApplePush.Unreachable",
        "Apple couldn't be reached to check the key. Nothing was saved; try again."
    );

    public static Error Rejected(string? field) =>
        new(
            "ApplePush.Rejected",
            field switch
            {
                "bundleId" => "Apple doesn't allow this key to call that app. Check the bundle ID. Nothing was saved.",
                "environment" => "This key doesn't work in the chosen environment. Nothing was saved.",
                _ => "Apple rejected the key. Check that the file, key ID and team ID go together. Nothing was saved.",
            }
        );

    // Nunca repite el valor: puede ser la clave real.
    public static Error FieldInvalid(string name) =>
        new("ApplePush.FieldInvalid", $"The value of '{name}' doesn't have the expected format.");
}
