using BuildingBlocks.Domain;
using BuildingBlocks.Results;

namespace TaxVision.Sms.Domain.Providers;

/// <summary>Por qué número salen los códigos de un solo uso (inicio de sesión, verificación y firma).</summary>
public enum SmsCodeSending
{
    /// <summary>Un solo número para todo: un STOP a una campaña también corta los códigos.</summary>
    SharedNumber = 1,

    /// <summary>Un número solo para códigos.</summary>
    SeparateNumber = 2,
}

/// <summary>
/// Orden en que la plataforma intenta enviar un SMS: el primero es el principal y los demás, el respaldo. También decide
/// si los códigos usan el mismo número que el resto. Fila única.
/// </summary>
public sealed class SmsRoutingPolicy : TenantlessAggregateRoot
{
    public const int MaxProviders = 3;
    public const string SingletonKey = "default";

    private SmsRoutingPolicy() { }

    /// <summary>Índice único: solo puede existir una fila.</summary>
    public string Key { get; private set; } = SingletonKey;

    /// <summary>Códigos en orden, separados por coma.</summary>
    public string ProviderCodes { get; private set; } = string.Empty;
    public SmsCodeSending CodeSending { get; private set; } = SmsCodeSending.SharedNumber;
    public DateTime UpdatedAtUtc { get; private set; }

    [UserReference(
        UserReferenceKind.Provenance,
        Note = "Operador del último cambio; null si vino de la configuración."
    )]
    public Guid? UpdatedByUserId { get; private set; }

    public byte[] RowVersion { get; private set; } = [];

    public IReadOnlyList<string> Order => ProviderCodes.Split(',', StringSplitOptions.RemoveEmptyEntries);

    /// <summary>De 1 a 3 proveedores distintos. <paramref name="canSend"/>: existe el adapter y tiene credenciales.</summary>
    public static Result Validate(IReadOnlyList<string> order, Func<string, bool> canSend)
    {
        if (order.Count is 0 or > MaxProviders || order.Distinct(StringComparer.Ordinal).Count() != order.Count)
            return Result.Failure(SmsProviderErrors.OrderInvalid);

        foreach (var code in order)
        {
            if (string.IsNullOrWhiteSpace(code) || !canSend(code))
                return Result.Failure(SmsProviderErrors.NotConfigured(code));
        }

        return Result.Success();
    }

    /// <param name="hasCodeNumber">El proveedor tiene un número guardado solo para códigos.</param>
    public static Result<SmsRoutingPolicy> Set(
        SmsRoutingPolicy? existing,
        IReadOnlyList<string> order,
        Func<string, bool> canSend,
        Guid? actorUserId,
        DateTime nowUtc,
        Func<string, bool>? hasCodeNumber = null
    )
    {
        var valid = Validate(order, canSend);
        if (valid.IsFailure)
            return Result.Failure<SmsRoutingPolicy>(valid.Error);

        var codes = string.Join(',', order);
        if (existing is not null && existing.ProviderCodes == codes)
            return Result.Success(existing);

        var codeNumberReady = hasCodeNumber is not null && order.Any(hasCodeNumber);
        if (existing is { CodeSending: SmsCodeSending.SeparateNumber } && hasCodeNumber is not null && !codeNumberReady)
            return Result.Failure<SmsRoutingPolicy>(SmsProviderErrors.CodeNumberRequired);

        // Primera carga: si ya había un número de códigos, se sigue usando.
        var policy =
            existing
            ?? new SmsRoutingPolicy
            {
                CodeSending = codeNumberReady ? SmsCodeSending.SeparateNumber : SmsCodeSending.SharedNumber,
            };
        policy.ProviderCodes = codes;
        policy.UpdatedAtUtc = nowUtc;
        policy.UpdatedByUserId = actorUserId;
        policy.AddDomainEvent(new SmsProviderSettingsChanged("routing"));
        return Result.Success(policy);
    }

    /// <summary>Un número para todo o uno aparte para códigos. El número guardado no se borra al dejar de usarlo.</summary>
    public Result ChangeCodeSending(
        SmsCodeSending mode,
        Func<string, bool> hasCodeNumber,
        Guid actorUserId,
        DateTime nowUtc
    )
    {
        if (!Enum.IsDefined(mode))
            return Result.Failure(SmsProviderErrors.CodeSendingInvalid);
        if (mode == SmsCodeSending.SeparateNumber && !Order.Any(hasCodeNumber))
            return Result.Failure(SmsProviderErrors.CodeNumberRequired);
        if (mode == CodeSending)
            return Result.Success();

        CodeSending = mode;
        UpdatedAtUtc = nowUtc;
        UpdatedByUserId = actorUserId;
        AddDomainEvent(new SmsProviderSettingsChanged("routing"));
        return Result.Success();
    }
}
