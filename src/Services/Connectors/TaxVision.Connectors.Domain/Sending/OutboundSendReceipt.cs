using BuildingBlocks.Domain;
using BuildingBlocks.Results;

namespace TaxVision.Connectors.Domain.Sending;

/// <summary>
/// Recibo de un envío por el buzón con clave de idempotencia (SCR-PC). Se reserva antes de llamar al proveedor y
/// guarda el resultado después: el mismo pedido devuelve el resultado guardado y nunca sale dos veces. Los recibos
/// automáticos del día cuentan para el tope diario del buzón. Caducan a los 7 días.
/// </summary>
public sealed class OutboundSendReceipt : TenantEntity
{
    public const int MaxKeyLength = 200;
    public static readonly TimeSpan Lifetime = TimeSpan.FromDays(7);

    private OutboundSendReceipt() { }

    public Guid AccountId { get; private set; }
    public string IdempotencyKey { get; private set; } = default!;

    /// <summary>Lo pidió un proceso automático (no el correo escrito por una persona): cuenta para el tope diario.</summary>
    public bool Automated { get; private set; }
    public OutboundSendReceiptStatus Status { get; private set; }
    public DateTime CreatedAtUtc { get; private set; }
    public DateTime? CompletedAtUtc { get; private set; }
    public string? ProviderMessageId { get; private set; }
    public string? ProviderThreadId { get; private set; }
    public string? InternetMessageId { get; private set; }
    public DateTime? SentAtUtc { get; private set; }

    public static Result<OutboundSendReceipt> Reserve(
        Guid tenantId,
        Guid accountId,
        string idempotencyKey,
        bool automated,
        DateTime nowUtc
    )
    {
        if (tenantId == Guid.Empty || accountId == Guid.Empty)
            return Result.Failure<OutboundSendReceipt>(
                new Error("OutboundSendReceipt.Account", "Tenant and account are required.")
            );
        if (string.IsNullOrWhiteSpace(idempotencyKey) || idempotencyKey.Trim().Length > MaxKeyLength)
            return Result.Failure<OutboundSendReceipt>(
                new Error("OutboundSendReceipt.Key", $"The idempotency key is required (max {MaxKeyLength}).")
            );

        var receipt = new OutboundSendReceipt
        {
            Id = Guid.NewGuid(),
            AccountId = accountId,
            IdempotencyKey = idempotencyKey.Trim(),
            Automated = automated,
            Status = OutboundSendReceiptStatus.Pending,
            CreatedAtUtc = nowUtc,
        };
        receipt.SetTenant(tenantId);
        return Result.Success(receipt);
    }

    /// <summary>El proveedor aceptó el correo: se guarda lo que devolvió para repetirlo.</summary>
    public void MarkSent(
        string? providerMessageId,
        string? providerThreadId,
        string? internetMessageId,
        DateTime sentAtUtc,
        DateTime nowUtc
    )
    {
        Status = OutboundSendReceiptStatus.Sent;
        ProviderMessageId = Truncate(providerMessageId, 500);
        ProviderThreadId = Truncate(providerThreadId, 500);
        InternetMessageId = Truncate(internetMessageId, 500);
        SentAtUtc = sentAtUtc;
        CompletedAtUtc = nowUtc;
    }

    /// <summary>El proveedor dijo que no salió: se puede volver a intentar con la misma clave.</summary>
    public void MarkFailed(DateTime nowUtc)
    {
        Status = OutboundSendReceiptStatus.Failed;
        CompletedAtUtc = nowUtc;
    }

    /// <summary>Nuevo intento tras un fallo cierto: vuelve a quedar reservado.</summary>
    public Result Retry(DateTime nowUtc)
    {
        if (Status != OutboundSendReceiptStatus.Failed)
            return Result.Failure(
                new Error("OutboundSendReceipt.NotRetryable", "Only a failed send can be tried again.")
            );
        Status = OutboundSendReceiptStatus.Pending;
        CreatedAtUtc = nowUtc;
        CompletedAtUtc = null;
        return Result.Success();
    }

    private static string? Truncate(string? value, int max) =>
        value is { Length: > 0 } && value.Length > max ? value[..max] : value;
}
