using BuildingBlocks.Persistence;
using BuildingBlocks.Results;
using TaxVision.Connectors.Application.Providers;
using TaxVision.Connectors.Domain.Accounts;
using TaxVision.Connectors.Domain.Sending;

namespace TaxVision.Connectors.Application.Messages;

/// <summary>
/// SCR-PC: reserva del recibo antes de llamar al proveedor y resultado después. Con la misma clave: lo guardado se
/// repite; un intento sin resultado nunca se repite; un fallo cierto se puede reintentar. Los automáticos respetan
/// el tope diario del buzón.
/// </summary>
internal sealed class SendReceiptGuard
{
    public const string TimeoutCode = "SendMessageHandler.Timeout";

    private static readonly SendReceiptGuard None = new(null, null);

    private readonly OutboundSendReceipt? _receipt;
    private readonly IUnitOfWork? _unitOfWork;

    private SendReceiptGuard(OutboundSendReceipt? receipt, IUnitOfWork? unitOfWork)
    {
        _receipt = receipt;
        _unitOfWork = unitOfWork;
    }

    /// <summary>Respuesta sin llamar al proveedor (repetición o tope); null = hay que enviar.</summary>
    public Result<SendMessageResult>? Replay { get; private init; }

    public static async Task<SendReceiptGuard> OpenAsync(
        SendMessageCommand cmd,
        IOutboundSendReceiptRepository? receipts,
        IAutomatedSendCapReader? cap,
        IUnitOfWork unitOfWork,
        CancellationToken ct
    )
    {
        if (receipts is null || string.IsNullOrWhiteSpace(cmd.IdempotencyKey))
            return None;

        var now = DateTime.UtcNow;
        var key = cmd.IdempotencyKey.Trim();
        var existing = await receipts.FindAsync(cmd.TenantId, cmd.AccountId, key, ct);
        if (existing is not null && existing.Status != OutboundSendReceiptStatus.Failed)
            return new SendReceiptGuard(null, null) { Replay = ReplayOf(existing) };

        if (cmd.Automated && await OverDailyCapAsync(cmd.AccountId, receipts, cap, now, ct))
            return new SendReceiptGuard(null, null) { Replay = DailyCapReached() };

        var receipt = existing ?? await ReserveNewAsync(cmd, key, receipts, now, ct);
        existing?.Retry(now);
        await unitOfWork.SaveChangesAsync(ct);
        return new SendReceiptGuard(receipt, unitOfWork);
    }

    /// <summary>Un timeout deja el recibo reservado: no se sabe si salió.</summary>
    public async Task CloseAsync(Result<SendMessageResult> sent)
    {
        if (_receipt is null || _unitOfWork is null)
            return;
        if (!sent.IsSuccess && sent.Error.Code == TimeoutCode)
            return;

        var now = DateTime.UtcNow;
        if (sent.IsSuccess)
            _receipt.MarkSent(
                sent.Value.ProviderMessageId,
                sent.Value.ProviderThreadId,
                sent.Value.InternetMessageId,
                sent.Value.SentAtUtc,
                now
            );
        else
            _receipt.MarkFailed(now);
        // El proveedor ya contestó: se guarda aunque se cancele la llamada.
        await _unitOfWork.SaveChangesAsync(CancellationToken.None);
    }

    private static async Task<OutboundSendReceipt> ReserveNewAsync(
        SendMessageCommand cmd,
        string key,
        IOutboundSendReceiptRepository receipts,
        DateTime now,
        CancellationToken ct
    )
    {
        // Sin trabajo de limpieza propio: los recibos vencidos del buzón se borran al insertar.
        await receipts.PurgeOlderThanAsync(cmd.AccountId, now - OutboundSendReceipt.Lifetime, ct);
        var receipt = OutboundSendReceipt.Reserve(cmd.TenantId, cmd.AccountId, key, cmd.Automated, now).Value;
        await receipts.AddAsync(receipt, ct);
        return receipt;
    }

    // Día UTC: cuenta lo reservado o enviado hoy por este buzón.
    private static async Task<bool> OverDailyCapAsync(
        Guid accountId,
        IOutboundSendReceiptRepository receipts,
        IAutomatedSendCapReader? cap,
        DateTime now,
        CancellationToken ct
    )
    {
        var limit = cap is null ? MailboxQuotaPolicy.DefaultAutomatedDailyCap : await cap.GetDailyCapAsync(ct);
        return await receipts.CountAutomatedSinceAsync(accountId, now.Date, ct) >= limit;
    }

    private static Result<SendMessageResult> ReplayOf(OutboundSendReceipt receipt) =>
        receipt.Status == OutboundSendReceiptStatus.Sent
            ? Result.Success(
                new SendMessageResult(
                    receipt.ProviderMessageId,
                    receipt.ProviderThreadId,
                    receipt.SentAtUtc ?? receipt.CreatedAtUtc,
                    receipt.InternetMessageId
                )
            )
            : Result.Failure<SendMessageResult>(
                new Error(
                    "SendMessageHandler.DuplicateInProgress",
                    "An earlier attempt with this key has no result yet; it is not sent again."
                )
            );

    private static Result<SendMessageResult> DailyCapReached() =>
        Result.Failure<SendMessageResult>(
            new Error("SendMessageHandler.DailyCapReached", "This mailbox reached its daily cap of automated emails.")
        );
}
