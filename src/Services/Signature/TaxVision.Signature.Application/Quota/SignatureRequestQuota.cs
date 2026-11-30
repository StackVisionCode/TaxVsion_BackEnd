using BuildingBlocks.Common;
using BuildingBlocks.Quotas;
using BuildingBlocks.Results;
using BuildingBlocks.TimeZones;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TaxVision.Signature.Application.Abstractions;
using TaxVision.Signature.Application.Limits;
using TaxVision.Signature.Domain.Quota;
using TaxVision.Signature.Domain.Requests;

namespace TaxVision.Signature.Application.Quota;

/// <summary>
/// Cuota de solicitudes de firma sobre el libro común (COM-007): una unidad por solicitud enviada, con el id de la
/// solicitud como operación. Enviar reserva y confirma en la transacción del envío; programar reserva en el período de
/// la fecha programada y el envío del programado la confirma sin poder fallar por cuota; cancelar el programado o un
/// fallo antes de enviar la devuelven. Firmar, reenviar, extender y recordar nunca pasan por aquí. El límite sale de la
/// proyección del plan en cada operación (null = ilimitado, el valor de plataforma).
/// </summary>
public sealed class SignatureRequestQuota(
    IQuotaLedger ledger,
    ITenantSignatureLimitsRepository limits,
    IOfficeTimeZone zones,
    SignatureUsagePublisher publisher,
    ICorrelationContext correlation,
    IOptions<SignatureQuotaOptions> options,
    ISignatureQuotaModeReader modes,
    TimeProvider clock,
    ILogger<SignatureRequestQuota> logger
)
{
    public const string Key = "signature.requests_per_period";

    private static readonly string OperationMismatchCode = QuotaErrors.OperationMismatch(Key, "operation").Code;

    public static string OperationIdFor(Guid requestId) => requestId.ToString("D");

    /// <summary>
    /// Antes de enviar, sin tocar el agregado. Un manual o un envío desde formulario sin cuota (en Enforce) →
    /// <c>Signature.Quota.Exceeded</c>; un programado usa su reserva y nunca se deniega.
    /// </summary>
    public async Task<Result<SignatureQuotaHold>> HoldForSendAsync(
        SignatureRequest request,
        bool manual,
        CancellationToken ct
    )
    {
        if (!AwaitsSending(request) || await modes.GetAsync(ct) == SignatureQuotaMode.Off)
            return Result.Success(SignatureQuotaHold.Untracked(request.TenantId, request.Id));

        var context = await ContextAsync(request.TenantId, ct);
        var scheduled = request is { Status: SignatureRequestStatus.Scheduled, ScheduledSendAtUtc: not null };
        var period = context.PeriodOf(scheduled ? request.ScheduledSendAtUtc!.Value : context.NowUtc);
        var mode = scheduled ? QuotaEnforcementMode.Measure : context.LedgerMode;
        var outcome = await ReserveAsync(request, period, mode, null, context, ct);
        // La reserva sigue viva con otro período (programado o reintento al cambiar de mes): ya cuenta.
        if (outcome.IsFailure)
            return outcome.Error.Code == OperationMismatchCode
                ? Result.Success(new SignatureQuotaHold(request.TenantId, request.Id, false, period, context.Limit))
                : Result.Failure<SignatureQuotaHold>(outcome.Error);
        if (!outcome.Value.IsAllowed)
            return Denied(request, manual, outcome.Value, period, context);

        var opened = outcome.Value.Decision == QuotaReserveDecision.Reserved;
        return Result.Success(new SignatureQuotaHold(request.TenantId, request.Id, opened, period, context.Limit));
    }

    /// <summary>El envío salió (antes de guardar, en la misma transacción): la unidad pasa a consumida.</summary>
    public async Task<SignatureQuotaMessages> CommitSendAsync(SignatureQuotaHold hold, CancellationToken ct)
    {
        if (hold.Period is not { } period)
            return SignatureQuotaMessages.Empty;

        var committed = await ledger.CommitAsync(hold.TenantId, Key, OperationIdFor(hold.SignatureRequestId), null, ct);
        if (committed.IsFailure)
        {
            logger.LogWarning(
                "Signature request {RequestId} of tenant {TenantId} could not confirm its quota unit: {Code}",
                hold.SignatureRequestId,
                hold.TenantId,
                committed.Error.Code
            );
            return SignatureQuotaMessages.Empty;
        }

        var before = hold.Opened ? committed.Value.Consumed - 1 : committed.Value.Consumed;
        return publisher.For(hold.TenantId, committed.Value, before, hold.Limit, period, correlation.CorrelationId);
    }

    /// <summary>El envío no salió: devuelve solo lo que abrió esta llamada (la reserva de un programado se queda).</summary>
    public async Task ReleaseHoldAsync(SignatureQuotaHold hold, CancellationToken ct)
    {
        if (hold.Tracked && hold.Opened)
            await ledger.ReleaseAsync(hold.TenantId, Key, OperationIdFor(hold.SignatureRequestId), ct);
    }

    /// <summary>
    /// Antes de programar, sin tocar el agregado: reserva en el período de la fecha programada (caduca con la fecha más
    /// el margen). Reprogramar suelta la reserva anterior; si la nueva no cabe, la anterior vuelve.
    /// </summary>
    public async Task<Result<SignatureQuotaHold>> HoldForScheduleAsync(
        SignatureRequest request,
        DateTime scheduledSendAtUtc,
        CancellationToken ct
    )
    {
        if (!AwaitsSending(request) || await modes.GetAsync(ct) == SignatureQuotaMode.Off)
            return Result.Success(SignatureQuotaHold.Untracked(request.TenantId, request.Id));

        var context = await ContextAsync(request.TenantId, ct);
        var period = context.PeriodOf(scheduledSendAtUtc);
        var previous = await ReleasePreviousScheduleAsync(request, context, ct);
        var outcome = await ReserveAsync(
            request,
            period,
            context.LedgerMode,
            ExpiryOf(scheduledSendAtUtc),
            context,
            ct
        );
        if (outcome.IsSuccess && outcome.Value.IsAllowed)
            return Result.Success(
                new SignatureQuotaHold(request.TenantId, request.Id, true, period, context.Limit, previous)
            );

        await RestorePreviousScheduleAsync(request, previous, ct);
        return outcome.IsFailure
            ? Result.Failure<SignatureQuotaHold>(outcome.Error)
            : Denied(request, manual: true, outcome.Value, period, context);
    }

    /// <summary>El programado quedó guardado: resumen de uso del período nuevo y, si se movió, del anterior.</summary>
    public async Task<SignatureQuotaMessages> ScheduledAsync(SignatureQuotaHold hold, CancellationToken ct)
    {
        if (hold.Period is not { } period)
            return SignatureQuotaMessages.Empty;

        var usage = await ledger.GetUsageAsync(hold.TenantId, Key, period.Key, ct);
        var messages = publisher.For(
            hold.TenantId,
            usage,
            usage.Consumed - 1,
            hold.Limit,
            period,
            correlation.CorrelationId
        );
        if (hold.Previous is not { } previous || previous.Key == period.Key)
            return messages;

        var left = await ledger.GetUsageAsync(hold.TenantId, Key, previous.Key, ct);
        var moved = publisher.For(
            hold.TenantId,
            left,
            left.Consumed + 1,
            hold.Limit,
            previous,
            correlation.CorrelationId
        );
        return new SignatureQuotaMessages([.. messages.Now, .. moved.Now], [.. messages.Later, .. moved.Later]);
    }

    /// <summary>El agregado rechazó la programación: deshace la reserva nueva y devuelve la anterior.</summary>
    public async Task UndoScheduleAsync(SignatureQuotaHold hold, SignatureRequest request, CancellationToken ct)
    {
        if (!hold.Tracked)
            return;
        await ledger.ReleaseAsync(hold.TenantId, Key, OperationIdFor(hold.SignatureRequestId), ct);
        await RestorePreviousScheduleAsync(request, hold.Previous, ct);
    }

    /// <summary>Se canceló un programado antes de ejecutarse: su unidad vuelve. Sin reserva no hace nada.</summary>
    public async Task<SignatureQuotaMessages> ReleaseScheduleAsync(
        Guid tenantId,
        Guid requestId,
        DateTime? scheduledSendAtUtc,
        CancellationToken ct
    )
    {
        if (await modes.GetAsync(ct) == SignatureQuotaMode.Off)
            return SignatureQuotaMessages.Empty;

        var released = await ledger.ReleaseAsync(tenantId, Key, OperationIdFor(requestId), ct);
        if (released.IsFailure)
            return SignatureQuotaMessages.Empty;

        var context = await ContextAsync(tenantId, ct);
        var period = context.PeriodOf(scheduledSendAtUtc ?? context.NowUtc);
        if (period.Key != released.Value.PeriodKey)
            return SignatureQuotaMessages.Empty;
        var usage = released.Value;
        return publisher.For(tenantId, usage, usage.Consumed + 1, context.Limit, period, correlation.CorrelationId);
    }

    /// <summary>Uso del período en curso, su límite y el reinicio (lo lee el asistente del CRM).</summary>
    public async Task<SignatureRequestsQuotaStatus> StatusAsync(Guid tenantId, CancellationToken ct)
    {
        var context = await ContextAsync(tenantId, ct);
        var period = context.PeriodOf(context.NowUtc);
        var usage = await ledger.GetUsageAsync(tenantId, Key, period.Key, ct);
        return new SignatureRequestsQuotaStatus(
            context.Limit is null ? "Unlimited" : "Limited",
            context.Limit,
            usage.Consumed,
            usage.Remaining(context.Limit),
            period.EndUtc,
            context.LedgerMode == QuotaEnforcementMode.Enforce
        );
    }

    /// <summary>Resumen sin regular: el período pedido (puesta al día) o el período en curso si tiene uso.</summary>
    public async Task<SignatureQuotaMessages> SummaryAsync(
        PublishSignatureUsageSummaryCommand command,
        CancellationToken ct
    )
    {
        if (command is { PeriodKey: { } key, PeriodStartUtc: { } start })
        {
            var pending = await ledger.GetUsageAsync(command.TenantId, Key, key, ct);
            return Single(
                publisher.Published(
                    command.TenantId,
                    pending,
                    key,
                    start,
                    command.PeriodEndUtc,
                    correlation.CorrelationId
                )
            );
        }

        var context = await ContextAsync(command.TenantId, ct);
        var period = context.PeriodOf(context.NowUtc);
        var usage = await ledger.GetUsageAsync(command.TenantId, Key, period.Key, ct);
        if (usage.UpdatedAtUtc is null)
            return SignatureQuotaMessages.Empty;
        return Single(
            publisher.Published(
                command.TenantId,
                usage,
                period.Key,
                period.StartUtc,
                period.EndUtc,
                correlation.CorrelationId
            )
        );
    }

    // Mismos estados que acepta SignatureRequest.Send: otra cosa la rechaza el agregado sin tocar la cuota.
    private static bool AwaitsSending(SignatureRequest request) =>
        request.Status
            is SignatureRequestStatus.Draft
                or SignatureRequestStatus.Ready
                or SignatureRequestStatus.Scheduled;

    private static SignatureQuotaMessages Single(object message) => new([message], []);

    private DateTime ExpiryOf(DateTime scheduledSendAtUtc) =>
        scheduledSendAtUtc.AddHours(options.Value.ScheduledReservationMarginHours);

    private async Task<QuotaContext> ContextAsync(Guid tenantId, CancellationToken ct)
    {
        var projection = await limits.GetByTenantIdAsync(tenantId, ct);
        var zone = await zones.ResolveAsync(tenantId, ct);
        var mode = await modes.GetAsync(ct);
        return new QuotaContext(
            projection?.RequestsPerPeriod,
            projection?.PeriodAnchorUtc,
            zone,
            mode == SignatureQuotaMode.Enforce ? QuotaEnforcementMode.Enforce : QuotaEnforcementMode.Measure,
            clock.GetUtcNow().UtcDateTime
        );
    }

    private async Task<Result<QuotaReservationOutcome>> ReserveAsync(
        SignatureRequest request,
        UsagePeriod period,
        QuotaEnforcementMode mode,
        DateTime? expiresAtUtc,
        QuotaContext context,
        CancellationToken ct
    )
    {
        var reservation = QuotaReservationRequest.Create(
            request.TenantId,
            Key,
            period.Key,
            1,
            OperationIdFor(request.Id),
            context.Limit,
            mode,
            expiresAtUtc
        );
        if (reservation.IsFailure)
            return Result.Failure<QuotaReservationOutcome>(reservation.Error);

        var outcome = await ledger.TryReserveAsync(reservation.Value, ct);
        if (outcome.IsSuccess && outcome.Value.LimitExceeded && mode == QuotaEnforcementMode.Measure)
            logger.LogInformation(
                "Signature request quota over the limit for tenant {TenantId}: used {Used} of {Limit}; in Enforce mode it would have been denied.",
                request.TenantId,
                outcome.Value.Usage.Consumed,
                outcome.Value.Limit
            );
        return outcome;
    }

    // Reprogramar: la reserva anterior se suelta antes de pedir la nueva (puede caer en otro período).
    private async Task<UsagePeriod?> ReleasePreviousScheduleAsync(
        SignatureRequest request,
        QuotaContext context,
        CancellationToken ct
    )
    {
        if (request is not { Status: SignatureRequestStatus.Scheduled, ScheduledSendAtUtc: { } previousAt })
            return null;
        var released = await ledger.ReleaseAsync(request.TenantId, Key, OperationIdFor(request.Id), ct);
        return released.IsSuccess ? context.PeriodOf(previousAt) : null;
    }

    // La programación anterior sigue en pie: vuelve su reserva (sin denegar: ya contaba).
    private async Task RestorePreviousScheduleAsync(
        SignatureRequest request,
        UsagePeriod? previous,
        CancellationToken ct
    )
    {
        if (previous is null || request.ScheduledSendAtUtc is not { } previousAt)
            return;
        var context = await ContextAsync(request.TenantId, ct);
        await ReserveAsync(request, previous, QuotaEnforcementMode.Measure, ExpiryOf(previousAt), context, ct);
    }

    private Result<SignatureQuotaHold> Denied(
        SignatureRequest request,
        bool manual,
        QuotaReservationOutcome outcome,
        UsagePeriod period,
        QuotaContext context
    )
    {
        if (!manual)
            logger.LogWarning(
                "Signature request {RequestId} of tenant {TenantId} left unsent: no signature requests left this period.",
                request.Id,
                request.TenantId
            );
        return Result.Failure<SignatureQuotaHold>(
            SignatureQuotaErrors.Exceeded(outcome.Usage.Remaining(context.Limit) ?? 0, context.Limit, period.EndUtc)
        );
    }

    private sealed record QuotaContext(
        long? Limit,
        DateTime? AnchorUtc,
        ResolvedTimeZone Zone,
        QuotaEnforcementMode LedgerMode,
        DateTime NowUtc
    )
    {
        public UsagePeriod PeriodOf(DateTime instantUtc) => UsagePeriod.MonthOf(instantUtc, AnchorUtc, Zone);
    }
}
