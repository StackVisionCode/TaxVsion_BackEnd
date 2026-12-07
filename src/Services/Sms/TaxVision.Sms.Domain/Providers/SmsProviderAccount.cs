using BuildingBlocks.Domain;
using BuildingBlocks.Results;

namespace TaxVision.Sms.Domain.Providers;

/// <summary>
/// Cuenta de la plataforma en un proveedor de SMS. Una fila por proveedor. Los secretos llegan en texto plano solo
/// para validarlos y se guardan ya cifrados; el dominio nunca los conserva.
/// </summary>
public sealed class SmsProviderAccount : TenantlessAggregateRoot
{
    public static readonly TimeSpan PreviousValueGrace = TimeSpan.FromHours(24);

    private readonly List<SmsProviderField> _fields = [];

    private SmsProviderAccount() { }

    public string Code { get; private set; } = default!;
    public long CredentialsVersion { get; private set; }
    public DateTime UpdatedAtUtc { get; private set; }

    [UserReference(
        UserReferenceKind.Provenance,
        Note = "Operador del último cambio; null si vino de la configuración."
    )]
    public Guid? UpdatedByUserId { get; private set; }

    public byte[] RowVersion { get; private set; } = [];

    public IReadOnlyList<SmsProviderField> Fields => _fields;

    public SmsProviderField? Field(string name) =>
        _fields.FirstOrDefault(field => string.Equals(field.Name, name, StringComparison.Ordinal));

    /// <summary>Valida el cambio sin tocar el agregado. Un valor vacío conserva el guardado.</summary>
    public static Result<IReadOnlyDictionary<string, string>> Validate(
        SmsProviderAccount? existing,
        string code,
        IReadOnlyDictionary<string, string?> values
    )
    {
        var definition = SmsProviderDefinitions.For(code);
        if (definition is null || (existing is not null && existing.Code != code))
            return Result.Failure<IReadOnlyDictionary<string, string>>(SmsProviderErrors.NotSupported);

        var incoming = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (name, raw) in values)
        {
            var field = definition.Find(name);
            if (field is null)
                return Result.Failure<IReadOnlyDictionary<string, string>>(SmsProviderErrors.UnknownField(name));

            var value = raw?.Trim();
            if (string.IsNullOrEmpty(value))
                continue;
            if (value.Length > SmsProviderDefinitions.MaxValueLength || !field.IsValid(value))
                return Result.Failure<IReadOnlyDictionary<string, string>>(SmsProviderErrors.FieldInvalid(field.Name));

            incoming[field.Name] = value;
        }

        if (existing is not null && existing.MovesToAnotherHost(incoming))
            return Result.Failure<IReadOnlyDictionary<string, string>>(SmsProviderErrors.CredentialRequired);

        var missing = definition.Fields.FirstOrDefault(field =>
            field.Required && !incoming.ContainsKey(field.Name) && existing?.Field(field.Name) is null
        );
        return missing is null
            ? Result.Success<IReadOnlyDictionary<string, string>>(incoming)
            : Result.Failure<IReadOnlyDictionary<string, string>>(SmsProviderErrors.FieldRequired(missing.Name));
    }

    // La credencial guardada nunca se envía a un servidor distinto: hay que escribirla de nuevo.
    private bool MovesToAnotherHost(IReadOnlyDictionary<string, string> incoming) =>
        incoming.TryGetValue(SmsProviderFields.BaseUrl, out var url)
        && Field(SmsProviderFields.BaseUrl) is { } saved
        && !string.Equals(new Uri(url).Host, new Uri(saved.Value).Host, StringComparison.OrdinalIgnoreCase)
        && new[] { SmsProviderFields.Credential, SmsProviderFields.ApiKey }.Any(name =>
            Field(name) is not null && !incoming.ContainsKey(name)
        );

    /// <summary>Alta o cambio. Sin cambios reales no sube la versión ni publica nada. Sin actor = primera carga.</summary>
    public static Result<SmsProviderAccount> Configure(
        SmsProviderAccount? existing,
        string code,
        IReadOnlyDictionary<string, string?> values,
        Func<string, string> protect,
        Guid? actorUserId,
        DateTime nowUtc
    )
    {
        var incoming = Validate(existing, code, values);
        if (incoming.IsFailure)
            return Result.Failure<SmsProviderAccount>(incoming.Error);

        var definition = SmsProviderDefinitions.For(code)!;
        var account = existing ?? new SmsProviderAccount { Code = code };
        var changed = existing is null;
        foreach (var (name, value) in incoming.Value)
            changed |= account.Store(definition.Find(name)!, value, protect, nowUtc);

        if (!changed)
            return Result.Success(account);

        account.CredentialsVersion++;
        account.UpdatedAtUtc = nowUtc;
        account.UpdatedByUserId = actorUserId;
        account.AddDomainEvent(new SmsProviderSettingsChanged(code));
        return Result.Success(account);
    }

    private bool Store(
        SmsProviderFieldDefinition definition,
        string value,
        Func<string, string> protect,
        DateTime nowUtc
    )
    {
        var current = Field(definition.Name);
        if (!definition.IsSecret && current?.Value == value)
            return false;

        var stored = definition.IsSecret ? protect(value) : value;
        var hint = definition.IsSecret ? value[^Math.Min(4, value.Length)..] : null;
        if (current is null)
            _fields.Add(SmsProviderField.Create(definition.Name, definition.IsSecret, stored, hint));
        else
            current.Replace(stored, hint, definition.Rotates ? nowUtc + PreviousValueGrace : null);
        return true;
    }
}

/// <summary>Valor guardado de un campo. Si es secreto, <see cref="Value"/> es el cifrado y <see cref="Hint"/> los últimos 4.</summary>
public sealed class SmsProviderField
{
    private SmsProviderField() { }

    public string Name { get; private set; } = default!;
    public bool IsSecret { get; private set; }
    public string Value { get; private set; } = default!;
    public string? Hint { get; private set; }

    /// <summary>Valor anterior aceptado hasta <see cref="PreviousValidUntilUtc"/> (firma de webhooks).</summary>
    public string? PreviousValue { get; private set; }
    public DateTime? PreviousValidUntilUtc { get; private set; }

    internal static SmsProviderField Create(string name, bool isSecret, string value, string? hint) =>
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

/// <summary>Cambió una cuenta o el orden de envío. Nunca lleva valores.</summary>
public sealed record SmsProviderSettingsChanged(string Subject) : IDomainEvent;
