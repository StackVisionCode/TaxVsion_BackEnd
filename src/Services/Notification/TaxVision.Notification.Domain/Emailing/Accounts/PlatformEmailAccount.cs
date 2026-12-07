using BuildingBlocks.Domain;
using BuildingBlocks.Results;

namespace TaxVision.Notification.Domain.Emailing.Accounts;

/// <summary>
/// Cuenta de correo de la plataforma que se edita en la consola: la de campañas y el secreto del webhook de SMTP2GO.
/// Una fila por código. Los secretos llegan en texto plano solo para validarlos y se guardan ya cifrados.
/// </summary>
public sealed class PlatformEmailAccount : BaseEntity
{
    public static readonly TimeSpan PreviousValueGrace = TimeSpan.FromHours(24);

    private readonly List<PlatformEmailAccountField> _fields = [];

    private PlatformEmailAccount() { }

    public string Code { get; private set; } = default!;
    public long Version { get; private set; }
    public DateTime UpdatedAtUtc { get; private set; }

    [UserReference(
        UserReferenceKind.Provenance,
        Note = "Operador del último cambio; null si vino de la configuración."
    )]
    public Guid? UpdatedByUserId { get; private set; }

    public byte[] RowVersion { get; private set; } = [];

    public IReadOnlyList<PlatformEmailAccountField> Fields => _fields;

    public PlatformEmailAccountField? Field(string name) =>
        _fields.FirstOrDefault(field => string.Equals(field.Name, name, StringComparison.Ordinal));

    /// <summary>Valida el cambio sin tocar el agregado. Un valor vacío conserva el guardado.</summary>
    public static Result<IReadOnlyDictionary<string, string>> Validate(
        PlatformEmailAccount? existing,
        string code,
        IReadOnlyDictionary<string, string?> values
    )
    {
        var definition = PlatformEmailAccountDefinitions.For(code);
        if (definition is null || (existing is not null && existing.Code != code))
            return Result.Failure<IReadOnlyDictionary<string, string>>(PlatformEmailAccountErrors.NotSupported);

        var incoming = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (name, raw) in values)
        {
            var field = definition.Find(name);
            if (field is null)
                return Result.Failure<IReadOnlyDictionary<string, string>>(
                    PlatformEmailAccountErrors.UnknownField(name)
                );

            var value = raw?.Trim();
            if (string.IsNullOrEmpty(value))
                continue;
            if (value.Length > PlatformEmailAccountDefinitions.MaxValueLength || !field.IsValid(value))
                return Result.Failure<IReadOnlyDictionary<string, string>>(
                    PlatformEmailAccountErrors.FieldInvalid(field.Name)
                );

            incoming[field.Name] = value;
        }

        // Otro servidor pide la contraseña de nuevo: la guardada nunca se envía a un sitio distinto.
        if (
            incoming.TryGetValue(PlatformEmailAccountFields.Host, out var host)
            && existing?.Field(PlatformEmailAccountFields.Host) is { } savedHost
            && !string.Equals(savedHost.Value, host, StringComparison.OrdinalIgnoreCase)
            && !incoming.ContainsKey(PlatformEmailAccountFields.Password)
        )
            return Result.Failure<IReadOnlyDictionary<string, string>>(PlatformEmailAccountErrors.PasswordRequired);

        var transport =
            incoming.GetValueOrDefault(PlatformEmailAccountFields.Transport)
            ?? existing?.Field(PlatformEmailAccountFields.Transport)?.Value;
        var missing = definition.Fields.FirstOrDefault(field =>
            field.Required
            && field.AppliesTo(transport)
            && !incoming.ContainsKey(field.Name)
            && existing?.Field(field.Name) is null
        );
        return missing is null
            ? Result.Success<IReadOnlyDictionary<string, string>>(incoming)
            : Result.Failure<IReadOnlyDictionary<string, string>>(
                PlatformEmailAccountErrors.FieldRequired(missing.Name)
            );
    }

    /// <summary>Alta o cambio. Sin cambios reales no sube la versión. Sin actor = primera carga.</summary>
    public static Result<PlatformEmailAccount> Configure(
        PlatformEmailAccount? existing,
        string code,
        IReadOnlyDictionary<string, string?> values,
        Func<string, string> protect,
        Guid? actorUserId,
        DateTime nowUtc
    )
    {
        var incoming = Validate(existing, code, values);
        if (incoming.IsFailure)
            return Result.Failure<PlatformEmailAccount>(incoming.Error);

        var definition = PlatformEmailAccountDefinitions.For(code)!;
        var account = existing ?? new PlatformEmailAccount { Code = code };
        var changed = existing is null;
        foreach (var (name, value) in incoming.Value)
            changed |= account.Store(definition.Find(name)!, value, protect, nowUtc);

        if (changed)
        {
            account.Version++;
            account.UpdatedAtUtc = nowUtc;
            account.UpdatedByUserId = actorUserId;
        }

        return Result.Success(account);
    }

    private bool Store(
        PlatformEmailAccountFieldDefinition definition,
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
            _fields.Add(PlatformEmailAccountField.Create(definition.Name, definition.IsSecret, stored, hint));
        else
            current.Replace(stored, hint, definition.Rotates ? nowUtc + PreviousValueGrace : null);
        return true;
    }
}

/// <summary>Valor guardado. Si es secreto, <see cref="Value"/> es el cifrado y <see cref="Hint"/> los últimos 4.</summary>
public sealed class PlatformEmailAccountField
{
    private PlatformEmailAccountField() { }

    public string Name { get; private set; } = default!;
    public bool IsSecret { get; private set; }
    public string Value { get; private set; } = default!;
    public string? Hint { get; private set; }

    /// <summary>Valor anterior aceptado hasta <see cref="PreviousValidUntilUtc"/> (secreto del webhook).</summary>
    public string? PreviousValue { get; private set; }
    public DateTime? PreviousValidUntilUtc { get; private set; }

    internal static PlatformEmailAccountField Create(string name, bool isSecret, string value, string? hint) =>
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
