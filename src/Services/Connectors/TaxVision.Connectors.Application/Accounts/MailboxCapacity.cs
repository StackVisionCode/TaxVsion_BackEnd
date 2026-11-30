using BuildingBlocks.Common;
using BuildingBlocks.Quotas;
using BuildingBlocks.Results;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TaxVision.Connectors.Domain.Accounts;
using Wolverine;

namespace TaxVision.Connectors.Application.Accounts;

/// <summary>
/// Tope de buzones conectados (COM-011) sobre el libro común, en la base de Connectors. Conectar reserva una unidad
/// si el buzón no tiene una viva (reautorizar no consume); desconectar la libera. Nunca desconecta un buzón: al
/// bajar el tope solo impide conectar más. El límite sale de la foto local en cada operación.
/// </summary>
public sealed class MailboxCapacity(
    IQuotaLedger ledger,
    IMailboxCapacityUnits units,
    IMailboxLimitReader limits,
    IOptions<MailboxCapacityOptions> options,
    IMailboxQuotaModeReader modes,
    ICorrelationContext correlation,
    TimeProvider clock,
    ILogger<MailboxCapacity> logger
)
{
    public const string Key = "email.max_connected_mailboxes";
    public const string LimitReachedCode = "Mailbox.Limit.Reached";

    public static Error LimitReached(long limit) =>
        new Error(LimitReachedCode, $"Your office can connect up to {limit} mailboxes.").WithParams(("limit", limit));

    /// <summary>Primera conexión del buzón: su id; las siguientes, id y número de conexión.</summary>
    public static string OperationIdFor(Guid accountId, int connection) =>
        connection == 0 ? accountId.ToString("D") : $"{accountId:D}:{connection}";

    /// <summary>
    /// Reserva la unidad del buzón. Null = no hace falta (modo Off o el buzón ya tiene la suya). Al tope en Enforce →
    /// <c>Mailbox.Limit.Reached</c> y no queda nada reservado.
    /// </summary>
    public async Task<Result<MailboxCapacityUnit?>> ReserveAsync(Guid tenantId, Guid accountId, CancellationToken ct)
    {
        var mode = await modes.GetAsync(ct);
        if (mode == MailboxCapacityMode.Off)
            return Result.Success<MailboxCapacityUnit?>(null);

        var history = await units.GetAsync(tenantId, accountId, ct);
        if (history.LiveOperationId is not null)
            return Result.Success<MailboxCapacityUnit?>(null);

        var limit = await limits.GetLimitAsync(tenantId, ct);
        var unit = new MailboxCapacityUnit(tenantId, accountId, OperationIdFor(accountId, history.Count));
        var outcome = await TryReserveAsync(unit, limit, mode, ct);
        if (outcome.IsFailure)
            return Result.Failure<MailboxCapacityUnit?>(outcome.Error);
        if (outcome.Value.LimitExceeded)
            RecordLimitHit(tenantId, mode, outcome.Value);
        return outcome.Value.IsAllowed
            ? Result.Success<MailboxCapacityUnit?>(unit)
            : Result.Failure<MailboxCapacityUnit?>(LimitReached(limit ?? 0));
    }

    /// <summary>El buzón quedó guardado: la unidad pasa a usada y se publica el resumen.</summary>
    public async Task ConfirmAsync(MailboxCapacityUnit? unit, IMessageBus outbox, CancellationToken ct)
    {
        if (unit is null)
            return;
        var usage = await ledger.CommitAsync(unit.TenantId, Key, unit.OperationId, null, ct);
        await PublishAsync(unit.TenantId, usage, outbox);
    }

    /// <summary>El alta falló antes de guardar: se devuelve la reserva sin consumir.</summary>
    public async Task CancelAsync(MailboxCapacityUnit? unit, CancellationToken ct)
    {
        if (unit is not null)
            await ledger.ReleaseAsync(unit.TenantId, Key, unit.OperationId, ct);
    }

    /// <summary>Buzón desconectado: su unidad deja de contar. Sin unidad viva no hace nada.</summary>
    public async Task ReleaseAsync(Guid tenantId, Guid accountId, IMessageBus outbox, CancellationToken ct)
    {
        if (await modes.GetAsync(ct) == MailboxCapacityMode.Off)
            return;

        var history = await units.GetAsync(tenantId, accountId, ct);
        if (history.LiveOperationId is not { } operationId)
            return;

        var usage =
            history.LiveStatus == QuotaReservationStatus.Committed
                ? await ledger.ReleaseUnitAsync(tenantId, Key, operationId, ct)
                : await ledger.ReleaseAsync(tenantId, Key, operationId, ct);
        await PublishAsync(tenantId, usage, outbox);
    }

    /// <summary>
    /// Conciliación: un buzón vivo sin unidad recibe una ya usada. Se mide sin tope (nunca se deniega ni se desconecta
    /// un buzón que ya está conectado). Repetirlo no cuenta dos veces: si ya tiene unidad viva no hace nada.
    /// </summary>
    public async Task<Result<QuotaUsage>> RestoreUnitAsync(Guid tenantId, Guid accountId, CancellationToken ct)
    {
        var history = await units.GetAsync(tenantId, accountId, ct);
        if (history.LiveOperationId is not null)
            return Result.Success(await ledger.GetUsageAsync(tenantId, Key, UsagePeriod.OngoingKey, ct));

        var operationId = OperationIdFor(accountId, history.Count);
        var request = QuotaReservationRequest.Create(
            tenantId,
            Key,
            UsagePeriod.Ongoing.Key,
            1,
            operationId,
            null,
            QuotaEnforcementMode.Measure,
            clock.GetUtcNow().UtcDateTime.AddMinutes(Math.Max(1, options.Value.ReservationMinutes))
        );
        if (request.IsFailure)
            return Result.Failure<QuotaUsage>(request.Error);
        var reserved = await ledger.TryReserveAsync(request.Value, ct);
        return reserved.IsFailure
            ? Result.Failure<QuotaUsage>(reserved.Error)
            : await ledger.CommitAsync(tenantId, Key, operationId, null, ct);
    }

    /// <summary>Conciliación: la unidad usada de un buzón que ya no está vivo deja de contar.</summary>
    public Task<Result<QuotaUsage>> ReleaseOrphanUnitAsync(Guid tenantId, string operationId, CancellationToken ct) =>
        ledger.ReleaseUnitAsync(tenantId, Key, operationId, ct);

    /// <summary>Publica el resumen de uso por el outbox de quien llama.</summary>
    public Task PublishUsageAsync(Guid tenantId, Result<QuotaUsage> usage, IMessageBus outbox) =>
        PublishAsync(tenantId, usage, outbox);

    /// <summary>
    /// Buzones por encima del tope (solo informativo): los conectados más recientes que no caben. Los desconectados
    /// no cuentan. Sin tope, ninguno.
    /// </summary>
    public static IReadOnlySet<Guid> OverLimitIds(IReadOnlyList<TenantEmailAccount> tenantAccounts, long? limit)
    {
        if (limit is not { } max)
            return new HashSet<Guid>();

        var live = new List<TenantEmailAccount>();
        foreach (var account in tenantAccounts)
            if (account.Status != TenantEmailAccountStatus.Disconnected)
                live.Add(account);
        live.Sort(
            (a, b) =>
            {
                var byDate = (a.ConnectedAtUtc ?? a.CreatedAtUtc).CompareTo(b.ConnectedAtUtc ?? b.CreatedAtUtc);
                return byDate != 0 ? byDate : a.Id.CompareTo(b.Id);
            }
        );

        var over = new HashSet<Guid>();
        for (var i = (int)Math.Min(max, live.Count); i < live.Count; i++)
            over.Add(live[i].Id);
        return over;
    }

    private async Task<Result<QuotaReservationOutcome>> TryReserveAsync(
        MailboxCapacityUnit unit,
        long? limit,
        MailboxCapacityMode mode,
        CancellationToken ct
    )
    {
        var request = QuotaReservationRequest.Create(
            unit.TenantId,
            Key,
            UsagePeriod.Ongoing.Key,
            1,
            unit.OperationId,
            limit,
            mode == MailboxCapacityMode.Enforce ? QuotaEnforcementMode.Enforce : QuotaEnforcementMode.Measure,
            clock.GetUtcNow().UtcDateTime.AddMinutes(Math.Max(1, options.Value.ReservationMinutes))
        );
        return request.IsFailure
            ? Result.Failure<QuotaReservationOutcome>(request.Error)
            : await ledger.TryReserveAsync(request.Value, ct);
    }

    private async Task PublishAsync(Guid tenantId, Result<QuotaUsage> usage, IMessageBus outbox)
    {
        if (usage.IsSuccess)
            await outbox.PublishAsync(MailboxUsagePublisher.Summary(tenantId, usage.Value, correlation.CorrelationId));
    }

    private void RecordLimitHit(Guid tenantId, MailboxCapacityMode mode, QuotaReservationOutcome outcome) =>
        logger.LogInformation(
            "Mailbox limit hit in {Mode} mode for tenant {TenantId}: {Used} of {Limit} connected.",
            mode,
            tenantId,
            outcome.Usage.Consumed,
            outcome.Limit
        );
}
