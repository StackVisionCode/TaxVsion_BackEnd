using BuildingBlocks.Domain;
using BuildingBlocks.Results;
using BuildingBlocks.Security;

namespace TaxVision.CloudStorage.Domain.Providers;

public enum DriveProviderAppStatus
{
    /// <summary>La que usan las conexiones nuevas. Una por proveedor.</summary>
    Current = 1,

    /// <summary>Reemplazada: sigue atendiendo los drives que se conectaron con ella.</summary>
    Retired = 2,
}

/// <summary>Cambio ya validado. <see cref="NewSecret"/> en texto plano, solo para probarlo y cifrarlo.</summary>
public sealed record DriveProviderAppChange(
    string Provider,
    string ClientId,
    string? NewSecret,
    bool ReplacesApp,
    IReadOnlyList<string> ChangedFields
);

/// <summary>
/// App de la plataforma en Google Drive, OneDrive o Dropbox con la que las oficinas conectan su almacenamiento. Un drive
/// queda atado a la app con la que se conectó: cambiar de app retira la anterior, no la borra. El secreto va cifrado.
/// </summary>
public sealed class DriveProviderApp : TenantlessAggregateRoot
{
    private DriveProviderApp() { }

    public string Provider { get; private set; } = default!;
    public string ClientId { get; private set; } = default!;
    public string ProtectedClientSecret { get; private set; } = default!;
    public string SecretHint { get; private set; } = default!;
    public DriveProviderAppStatus Status { get; private set; }
    public DateTime CreatedAtUtc { get; private set; }
    public DateTime UpdatedAtUtc { get; private set; }

    [UserReference(
        UserReferenceKind.Provenance,
        Note = "Operador del último cambio; null si vino de la configuración."
    )]
    public Guid? UpdatedByUserId { get; private set; }

    public DateTime? RetiredAtUtc { get; private set; }
    public byte[] RowVersion { get; private set; } = [];

    /// <summary>Mismo client id; los proveedores no distinguen mayúsculas.</summary>
    public bool Is(string clientId) => string.Equals(ClientId, clientId, StringComparison.OrdinalIgnoreCase);

    /// <summary>Valida sin tocar nada. Un valor vacío conserva el guardado; otra app exige su propio secreto.</summary>
    public static Result<DriveProviderAppChange> Prepare(
        DriveProviderApp? current,
        string provider,
        IReadOnlyDictionary<string, string?> values
    )
    {
        if (!CloudProviderIds.IsKnown(provider))
            return Result.Failure<DriveProviderAppChange>(DriveProviderAppErrors.NotSupported);

        var incoming = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (name, raw) in values)
        {
            if (!DriveProviderAppFields.All.Contains(name))
                return Result.Failure<DriveProviderAppChange>(DriveProviderAppErrors.UnknownField(name));
            var value = raw?.Trim();
            if (string.IsNullOrEmpty(value))
                continue;
            if (
                value.Length > DriveProviderAppFields.MaxValueLength
                || !DriveProviderAppFields.IsValid(provider, name, value)
            )
                return Result.Failure<DriveProviderAppChange>(DriveProviderAppErrors.FieldInvalid(name));
            if (name == DriveProviderAppFields.ClientId && current?.Is(value) == true)
                continue;
            incoming[name] = value;
        }

        var newClientId = incoming.GetValueOrDefault(DriveProviderAppFields.ClientId);
        var newSecret = incoming.GetValueOrDefault(DriveProviderAppFields.ClientSecret);
        if (current is null && newClientId is null)
            return Result.Failure<DriveProviderAppChange>(
                DriveProviderAppErrors.FieldRequired(DriveProviderAppFields.ClientId)
            );
        if (newClientId is not null && newSecret is null)
            return Result.Failure<DriveProviderAppChange>(
                DriveProviderAppErrors.FieldRequired(DriveProviderAppFields.ClientSecret)
            );

        return Result.Success(
            new DriveProviderAppChange(
                provider,
                newClientId ?? current!.ClientId,
                newSecret,
                ReplacesApp: current is not null && newClientId is not null,
                incoming.Keys.Order(StringComparer.Ordinal).ToList()
            )
        );
    }

    public static DriveProviderApp Register(
        DriveProviderAppChange change,
        ISecretProtector protector,
        Guid? actorUserId,
        DateTime nowUtc
    )
    {
        var app = new DriveProviderApp
        {
            Provider = change.Provider,
            ClientId = change.ClientId,
            CreatedAtUtc = nowUtc,
        };
        app.Apply(change, protector, actorUserId, nowUtc);
        return app;
    }

    /// <summary>Guarda el cambio en esta app y la deja vigente (también si estaba retirada).</summary>
    public void Apply(DriveProviderAppChange change, ISecretProtector protector, Guid? actorUserId, DateTime nowUtc)
    {
        if (change.NewSecret is { } secret)
        {
            ProtectedClientSecret = protector.Protect(secret);
            SecretHint = secret[^Math.Min(4, secret.Length)..];
        }
        Status = DriveProviderAppStatus.Current;
        RetiredAtUtc = null;
        Touch(actorUserId, nowUtc);
    }

    /// <summary>Deja de usarse para conectar; sus drives siguen funcionando.</summary>
    public void Retire(Guid? actorUserId, DateTime nowUtc)
    {
        Status = DriveProviderAppStatus.Retired;
        RetiredAtUtc = nowUtc;
        Touch(actorUserId, nowUtc);
    }

    /// <summary>Avisa del borrado; quien llama quita la fila.</summary>
    public void MarkRemoved() => AddDomainEvent(new DriveProviderAppsChanged(Provider));

    private void Touch(Guid? actorUserId, DateTime nowUtc)
    {
        UpdatedAtUtc = nowUtc;
        UpdatedByUserId = actorUserId;
        AddDomainEvent(new DriveProviderAppsChanged(Provider));
    }
}

/// <summary>Cambiaron las apps de un proveedor. Nunca lleva valores.</summary>
public sealed record DriveProviderAppsChanged(string Provider) : IDomainEvent;
