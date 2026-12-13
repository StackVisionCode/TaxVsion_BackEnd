using BuildingBlocks.Domain;
using BuildingBlocks.Results;
using TaxVision.Connectors.Domain.Shared;

namespace TaxVision.Connectors.Domain.Providers;

public enum MailProviderAppStatus
{
    /// <summary>La que usan las conexiones nuevas. Una por proveedor.</summary>
    Current = 1,

    /// <summary>Reemplazada: sigue atendiendo los buzones que se conectaron con ella.</summary>
    Retired = 2,
}

/// <summary>Cambio ya validado. <see cref="NewSecret"/> en texto plano, solo para probarlo y cifrarlo.</summary>
public sealed record MailProviderAppChange(
    ProviderCode Provider,
    string ClientId,
    string? NewSecret,
    string? DirectoryId,
    string? PushTopic,
    string? PushAudience,
    bool ReplacesApp,
    IReadOnlyList<string> ChangedFields
);

/// <summary>
/// App de la plataforma en Google o Microsoft con la que las oficinas conectan sus buzones. Un buzón queda atado a la
/// app con la que se conectó: cambiar de app retira la anterior, no la borra. El secreto se guarda cifrado.
/// </summary>
public sealed class MailProviderApp : TenantlessAggregateRoot
{
    private MailProviderApp() { }

    public ProviderCode Provider { get; private set; }
    public string ClientId { get; private set; } = default!;
    public EncryptedSecret ClientSecret { get; private set; } = default!;
    public string SecretHint { get; private set; } = default!;

    /// <summary>Microsoft: directorio que puede conectar ("common" = cualquiera).</summary>
    public string? DirectoryId { get; private set; }

    /// <summary>Google: tema de Pub/Sub por el que Gmail avisa. Es del mismo proyecto que la app.</summary>
    public string? PushTopic { get; private set; }

    /// <summary>Google: audiencia que firma Pub/Sub en cada aviso.</summary>
    public string? PushAudience { get; private set; }

    /// <summary>Microsoft: valor secreto que vuelve en cada aviso (clientState). Lo genera el sistema.</summary>
    public EncryptedSecret? NotificationSecret { get; private set; }

    public MailProviderAppStatus Status { get; private set; }
    public DateTime CreatedAtUtc { get; private set; }
    public DateTime UpdatedAtUtc { get; private set; }

    [UserReference(
        UserReferenceKind.Provenance,
        Note = "Operador del último cambio; null si vino de la configuración."
    )]
    public Guid? UpdatedByUserId { get; private set; }

    public DateTime? RetiredAtUtc { get; private set; }
    public byte[] RowVersion { get; private set; } = [];

    /// <summary>Mismo client id; Microsoft y Google no distinguen mayúsculas.</summary>
    public bool Is(string clientId) => string.Equals(ClientId, clientId, StringComparison.OrdinalIgnoreCase);

    /// <summary>Valida sin tocar nada. Un valor vacío conserva el guardado; otra app exige su propio secreto.</summary>
    /// <param name="fromConfiguration">Al copiar las variables de entorno bastan el client id y el secreto.</param>
    public static Result<MailProviderAppChange> Prepare(
        MailProviderApp? current,
        ProviderCode provider,
        IReadOnlyDictionary<string, string?> values,
        bool fromConfiguration = false
    )
    {
        var fields = MailProviderAppFields.For(provider);
        if (fields.Count == 0)
            return Result.Failure<MailProviderAppChange>(MailProviderAppErrors.NotSupported);

        var incoming = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (name, raw) in values)
        {
            var field = fields.FirstOrDefault(f => f.Name == name);
            if (field is null)
                return Result.Failure<MailProviderAppChange>(MailProviderAppErrors.UnknownField(name));
            var value = raw?.Trim();
            if (string.IsNullOrEmpty(value))
                continue;
            if (value.Length > MailProviderAppFields.MaxValueLength || !field.IsValid(value))
                return Result.Failure<MailProviderAppChange>(MailProviderAppErrors.FieldInvalid(name));
            var unchanged =
                name == MailProviderAppFields.ClientId ? current?.Is(value) == true : value == current?.ValueOf(name);
            if (!unchanged)
                incoming[name] = value;
        }

        if (provider == ProviderCode.Graph && current?.DirectoryId is null)
            incoming.TryAdd(MailProviderAppFields.DirectoryId, MailProviderAppFields.DefaultDirectory);

        var replacesApp = current is not null && incoming.ContainsKey(MailProviderAppFields.ClientId);
        var missing = fields.FirstOrDefault(field =>
            !incoming.ContainsKey(field.Name)
            && (!fromConfiguration || field.IsSecret || field.Name == MailProviderAppFields.ClientId)
            && (field.IsSecret ? current is null || replacesApp : current?.ValueOf(field.Name) is null)
        );
        if (missing is not null)
            return Result.Failure<MailProviderAppChange>(MailProviderAppErrors.FieldRequired(missing.Name));

        string? Merged(string name) => incoming.GetValueOrDefault(name) ?? current?.ValueOf(name);
        return Result.Success(
            new MailProviderAppChange(
                provider,
                Merged(MailProviderAppFields.ClientId)!,
                incoming.GetValueOrDefault(MailProviderAppFields.ClientSecret),
                Merged(MailProviderAppFields.DirectoryId),
                Merged(MailProviderAppFields.PushTopic),
                Merged(MailProviderAppFields.PushAudience),
                replacesApp,
                incoming.Keys.Order(StringComparer.Ordinal).ToList()
            )
        );
    }

    /// <param name="notificationSecret">Solo Microsoft: el valor que Graph devolverá en cada aviso.</param>
    public static MailProviderApp Register(
        MailProviderAppChange change,
        string? notificationSecret,
        IEncryptedSecretProtector protector,
        Guid? actorUserId,
        DateTime nowUtc
    )
    {
        var app = new MailProviderApp
        {
            Provider = change.Provider,
            ClientId = change.ClientId,
            CreatedAtUtc = nowUtc,
            NotificationSecret = notificationSecret is null ? null : protector.Protect(notificationSecret),
        };
        app.Apply(change, protector, actorUserId, nowUtc);
        return app;
    }

    /// <summary>Guarda el cambio en esta app y la deja vigente (también si estaba retirada).</summary>
    public void Apply(
        MailProviderAppChange change,
        IEncryptedSecretProtector protector,
        Guid? actorUserId,
        DateTime nowUtc
    )
    {
        if (change.NewSecret is { } secret)
        {
            ClientSecret = protector.Protect(secret);
            SecretHint = secret[^Math.Min(4, secret.Length)..];
        }
        DirectoryId = change.DirectoryId;
        PushTopic = change.PushTopic;
        PushAudience = change.PushAudience;
        Status = MailProviderAppStatus.Current;
        RetiredAtUtc = null;
        Touch(actorUserId, nowUtc);
    }

    /// <summary>Deja de usarse para conectar; sus buzones siguen funcionando.</summary>
    public void Retire(Guid? actorUserId, DateTime nowUtc)
    {
        Status = MailProviderAppStatus.Retired;
        RetiredAtUtc = nowUtc;
        Touch(actorUserId, nowUtc);
    }

    /// <summary>Avisa del borrado; quien llama quita la fila.</summary>
    public void MarkRemoved() => AddDomainEvent(new MailProviderAppsChanged(Provider.ToString()));

    /// <summary>Valor visible de un campo; null para el secreto.</summary>
    public string? ValueOf(string field) =>
        field switch
        {
            MailProviderAppFields.ClientId => ClientId,
            MailProviderAppFields.DirectoryId => DirectoryId,
            MailProviderAppFields.PushTopic => PushTopic,
            MailProviderAppFields.PushAudience => PushAudience,
            _ => null,
        };

    private void Touch(Guid? actorUserId, DateTime nowUtc)
    {
        UpdatedAtUtc = nowUtc;
        UpdatedByUserId = actorUserId;
        AddDomainEvent(new MailProviderAppsChanged(Provider.ToString()));
    }
}

/// <summary>Cambiaron las apps de un proveedor. Nunca lleva valores.</summary>
public sealed record MailProviderAppsChanged(string Provider) : IDomainEvent;
