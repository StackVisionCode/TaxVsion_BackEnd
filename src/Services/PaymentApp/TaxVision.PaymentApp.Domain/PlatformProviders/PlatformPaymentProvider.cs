using BuildingBlocks.Domain;
using BuildingBlocks.Results;
using TaxVision.PaymentApp.Domain.ValueObjects;

namespace TaxVision.PaymentApp.Domain.PlatformProviders;

/// <summary>
/// Credenciales con las que la plataforma cobra a las oficinas (Stripe, PayPal, Intellipay). Una fila por proveedor.
/// Los secretos llegan en texto plano solo para validarlos y se guardan ya cifrados; el dominio nunca los conserva.
/// </summary>
public sealed class PlatformPaymentProvider : TenantlessAggregateRoot
{
    public static readonly TimeSpan PreviousValueGrace = TimeSpan.FromHours(24);

    private readonly List<PlatformProviderField> _fields = [];

    public PaymentProviderCode Code { get; private set; }
    public ProviderMode Mode { get; private set; }
    public long CredentialsVersion { get; private set; }
    public DateTime UpdatedAtUtc { get; private set; }

    [UserReference(UserReferenceKind.Provenance)]
    public Guid? UpdatedByUserId { get; private set; }

    public byte[] RowVersion { get; private set; } = [];

    public IReadOnlyList<PlatformProviderField> Fields => _fields;

    private PlatformPaymentProvider() { }

    public PlatformProviderField? Field(string name) =>
        _fields.FirstOrDefault(field => string.Equals(field.Name, name, StringComparison.Ordinal));

    /// <summary>
    /// Alta o cambio desde la consola. Un valor vacío conserva el guardado. Cambiar entre Test y Live exige
    /// <paramref name="confirmLive"/>. Sin cambios reales no sube la versión ni publica nada.
    /// </summary>
    public static Result<PlatformPaymentProvider> Configure(
        PlatformPaymentProvider? existing,
        PaymentProviderCode code,
        IReadOnlyDictionary<string, string?> values,
        bool confirmLive,
        Func<string, string> protect,
        Guid actorUserId,
        DateTime nowUtc
    )
    {
        if (actorUserId == Guid.Empty)
            return Result.Failure<PlatformPaymentProvider>(PlatformProviderErrors.ActorRequired);

        return Apply(existing, code, values, confirmLive, protect, actorUserId, nowUtc);
    }

    /// <summary>Primera carga desde las variables de entorno: refleja lo que ya está en uso, sin operador.</summary>
    public static Result<PlatformPaymentProvider> SeedFromConfiguration(
        PaymentProviderCode code,
        IReadOnlyDictionary<string, string?> values,
        Func<string, string> protect,
        DateTime nowUtc
    ) => Apply(null, code, values, confirmLive: true, protect, actorUserId: null, nowUtc);

    /// <summary>Valida el cambio sin tocar el agregado. Devuelve los valores que se guardarían y el modo resultante.</summary>
    public static Result<PlatformProviderChange> Validate(
        PlatformPaymentProvider? existing,
        PaymentProviderCode code,
        IReadOnlyDictionary<string, string?> values,
        bool confirmLive
    )
    {
        var definition = PlatformPaymentProviderDefinitions.For(code);
        if (definition is null || (existing is not null && existing.Code != code))
            return Result.Failure<PlatformProviderChange>(PlatformProviderErrors.NotSupported);

        var incoming = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (name, raw) in values)
        {
            var field = definition.Find(name);
            if (field is null)
                return Result.Failure<PlatformProviderChange>(PlatformProviderErrors.UnknownField(name));

            var value = raw?.Trim();
            if (string.IsNullOrEmpty(value))
                continue;
            if (value.Length > PlatformPaymentProviderDefinitions.MaxValueLength || !field.IsValid(value))
                return Result.Failure<PlatformProviderChange>(PlatformProviderErrors.FieldInvalid(field.Name));

            incoming[field.Name] = value;
        }

        foreach (var field in definition.Fields.Where(field => field.Required))
        {
            if (!incoming.ContainsKey(field.Name) && existing?.Field(field.Name) is null)
                return Result.Failure<PlatformProviderChange>(PlatformProviderErrors.FieldRequired(field.Name));
        }

        var currentMode = existing?.Mode;
        var nextMode = currentMode ?? definition.DefaultMode;
        if (definition.ModeField is { } modeField && incoming.TryGetValue(modeField, out var modeValue))
            nextMode = definition.ModeOf(modeValue) ?? nextMode;

        var modeChanges = currentMode is null ? nextMode == ProviderMode.Live : nextMode != currentMode;
        return modeChanges && !confirmLive
            ? Result.Failure<PlatformProviderChange>(PlatformProviderErrors.LiveNotConfirmed)
            : Result.Success(new PlatformProviderChange(incoming, nextMode));
    }

    private static Result<PlatformPaymentProvider> Apply(
        PlatformPaymentProvider? existing,
        PaymentProviderCode code,
        IReadOnlyDictionary<string, string?> values,
        bool confirmLive,
        Func<string, string> protect,
        Guid? actorUserId,
        DateTime nowUtc
    )
    {
        var change = Validate(existing, code, values, confirmLive);
        if (change.IsFailure)
            return Result.Failure<PlatformPaymentProvider>(change.Error);

        var definition = PlatformPaymentProviderDefinitions.For(code)!;
        var nextMode = change.Value.Mode;
        var provider = existing ?? new PlatformPaymentProvider { Code = code };
        var changed = existing is null || nextMode != existing.Mode;
        foreach (var (name, value) in change.Value.Values)
        {
            var field = definition.Find(name)!;
            changed |= provider.Store(field, value, protect, nowUtc);
        }

        if (!changed)
            return Result.Success(provider);

        provider.Mode = nextMode;
        provider.CredentialsVersion++;
        provider.UpdatedAtUtc = nowUtc;
        provider.UpdatedByUserId = actorUserId;
        provider.AddDomainEvent(new PlatformPaymentProviderConfigured(provider.Code, provider.CredentialsVersion));
        return Result.Success(provider);
    }

    private bool Store(ProviderFieldDefinition definition, string value, Func<string, string> protect, DateTime nowUtc)
    {
        var current = Field(definition.Name);
        if (!definition.IsSecret && current?.Value == value)
            return false;

        var stored = definition.IsSecret ? protect(value) : value;
        var hint = definition.IsSecret ? value[^Math.Min(4, value.Length)..] : null;
        if (current is null)
        {
            _fields.Add(PlatformProviderField.Create(definition.Name, definition.IsSecret, stored, hint));
            return true;
        }

        current.Replace(stored, hint, definition.Rotates ? nowUtc + PreviousValueGrace : null);
        return true;
    }
}

/// <summary>Cambio ya validado: valores en claro solo en memoria, hasta cifrarlos.</summary>
public sealed record PlatformProviderChange(IReadOnlyDictionary<string, string> Values, ProviderMode Mode);

/// <summary>Valor guardado de un campo. Si es secreto, <see cref="Value"/> es el cifrado y <see cref="Hint"/> los últimos 4.</summary>
public sealed class PlatformProviderField
{
    public string Name { get; private set; } = default!;
    public bool IsSecret { get; private set; }
    public string Value { get; private set; } = default!;
    public string? Hint { get; private set; }

    /// <summary>Valor anterior aceptado hasta <see cref="PreviousValidUntilUtc"/> (rotación de webhooks).</summary>
    public string? PreviousValue { get; private set; }
    public DateTime? PreviousValidUntilUtc { get; private set; }

    private PlatformProviderField() { }

    internal static PlatformProviderField Create(string name, bool isSecret, string value, string? hint) =>
        new()
        {
            Name = name,
            IsSecret = isSecret,
            Value = value,
            Hint = hint,
        };

    internal void Replace(string value, string? hint, DateTime? keepPreviousUntilUtc)
    {
        PreviousValue = keepPreviousUntilUtc is null ? null : Value;
        PreviousValidUntilUtc = keepPreviousUntilUtc;
        Value = value;
        Hint = hint;
    }

    public bool PreviousIsValidAt(DateTime nowUtc) => PreviousValue is not null && PreviousValidUntilUtc > nowUtc;
}

/// <summary>Las credenciales de un proveedor cambiaron. Solo código y versión: nunca valores.</summary>
public sealed record PlatformPaymentProviderConfigured(PaymentProviderCode Code, long CredentialsVersion)
    : IDomainEvent;
