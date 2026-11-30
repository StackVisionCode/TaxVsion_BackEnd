using BuildingBlocks.Results;

namespace BuildingBlocks.Quotas;

/// <summary>
/// Pedido de reserva. <see cref="OperationId"/> es el id natural de la operación (solicitud, documento, grabación),
/// sin datos personales. <see cref="Limit"/> lo lee el servicio de su proyección local en cada operación; null =
/// ilimitado (se cuenta igual). <see cref="ExpiresAtUtc"/> deja que <see cref="IQuotaLedger.ExpireAsync"/> la libere.
/// </summary>
public sealed record QuotaReservationRequest
{
    public const int KeyMaxLength = 100;
    public const int PeriodKeyMaxLength = 32;
    public const int OperationIdMaxLength = 128;

    public Guid TenantId { get; }
    public string Key { get; }
    public string PeriodKey { get; }
    public long Amount { get; }
    public string OperationId { get; }
    public long? Limit { get; }
    public QuotaEnforcementMode Mode { get; }
    public DateTime? ExpiresAtUtc { get; }

    public bool IsUnlimited => Limit is null;

    private QuotaReservationRequest(
        Guid tenantId,
        string key,
        string periodKey,
        long amount,
        string operationId,
        long? limit,
        QuotaEnforcementMode mode,
        DateTime? expiresAtUtc
    )
    {
        TenantId = tenantId;
        Key = key;
        PeriodKey = periodKey;
        Amount = amount;
        OperationId = operationId;
        Limit = limit;
        Mode = mode;
        ExpiresAtUtc = expiresAtUtc;
    }

    public static Result<QuotaReservationRequest> Create(
        Guid tenantId,
        string key,
        string periodKey,
        long amount,
        string operationId,
        long? limit,
        QuotaEnforcementMode mode = QuotaEnforcementMode.Enforce,
        DateTime? expiresAtUtc = null
    )
    {
        var invalid = InvalidField(tenantId, key, periodKey, amount, operationId, limit);
        return invalid is null
            ? Result.Success(
                new QuotaReservationRequest(
                    tenantId,
                    key.Trim(),
                    periodKey.Trim(),
                    amount,
                    operationId.Trim(),
                    limit,
                    mode,
                    expiresAtUtc
                )
            )
            : Result.Failure<QuotaReservationRequest>(QuotaErrors.InvalidRequest(invalid));
    }

    private static string? InvalidField(
        Guid tenantId,
        string? key,
        string? periodKey,
        long amount,
        string? operationId,
        long? limit
    )
    {
        if (tenantId == Guid.Empty)
            return "tenantId";
        if (!Fits(key, KeyMaxLength))
            return "key";
        if (!Fits(periodKey, PeriodKeyMaxLength))
            return "periodKey";
        if (!Fits(operationId, OperationIdMaxLength))
            return "operationId";
        if (amount <= 0)
            return "amount";
        return limit < 0 ? "limit" : null;
    }

    private static bool Fits(string? value, int maxLength) =>
        !string.IsNullOrWhiteSpace(value) && value.Trim().Length <= maxLength;
}
