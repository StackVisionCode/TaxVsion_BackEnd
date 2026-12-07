using BuildingBlocks.Domain;
using BuildingBlocks.Results;

namespace TaxVision.Sms.Domain.Providers;

/// <summary>
/// Orden en que la plataforma intenta enviar un SMS: el primero es el principal y los demás, el respaldo. Fila única.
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

    public static Result<SmsRoutingPolicy> Set(
        SmsRoutingPolicy? existing,
        IReadOnlyList<string> order,
        Func<string, bool> canSend,
        Guid? actorUserId,
        DateTime nowUtc
    )
    {
        var valid = Validate(order, canSend);
        if (valid.IsFailure)
            return Result.Failure<SmsRoutingPolicy>(valid.Error);

        var codes = string.Join(',', order);
        if (existing is not null && existing.ProviderCodes == codes)
            return Result.Success(existing);

        var policy = existing ?? new SmsRoutingPolicy();
        policy.ProviderCodes = codes;
        policy.UpdatedAtUtc = nowUtc;
        policy.UpdatedByUserId = actorUserId;
        policy.AddDomainEvent(new SmsProviderSettingsChanged("routing"));
        return Result.Success(policy);
    }
}
