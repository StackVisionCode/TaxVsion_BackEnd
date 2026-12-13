using BuildingBlocks.Common;
using Microsoft.Extensions.Logging.Abstractions;
using TaxVision.Campaigns.Application.Contacts.Abstractions;
using TaxVision.Campaigns.Application.Runs;
using TaxVision.Campaigns.Application.Runs.Abstractions;
using TaxVision.Campaigns.Application.Runs.Commands;
using TaxVision.Campaigns.Application.Scheduling.Commands;
using TaxVision.Campaigns.Application.Senders.Abstractions;
using TaxVision.Campaigns.Domain.Campaigns;
using TaxVision.Campaigns.Domain.Runs;
using TaxVision.Campaigns.Domain.Senders;

namespace TaxVision.Campaigns.Tests.Fakes;

internal sealed class FakeCampaignRunRepository : ICampaignRunRepository
{
    public List<CampaignRun> Runs { get; } = [];

    public Task<CampaignRun?> GetByIdAsync(Guid tenantId, Guid id, CancellationToken ct = default) =>
        Task.FromResult(Runs.Find(r => r.TenantId == tenantId && r.Id == id));

    public Task<CampaignRun?> GetForResultAsync(
        Guid tenantId,
        Guid runId,
        string dispatchId,
        CancellationToken ct = default
    ) => GetByIdAsync(tenantId, runId, ct);

    public Task<CampaignRun?> GetForDispatchResultAsync(
        Guid tenantId,
        string dispatchId,
        CancellationToken ct = default
    ) => Task.FromResult(Runs.Find(r => r.TenantId == tenantId && r.Recipients.Any(x => x.DispatchId == dispatchId)));

    public Task<CampaignRun?> GetForRecipientResultAsync(
        Guid tenantId,
        Guid recipientId,
        CancellationToken ct = default
    ) => Task.FromResult(Runs.Find(r => r.TenantId == tenantId && r.Recipients.Any(x => x.Id == recipientId)));

    public Task<PagedResult<CampaignRun>> ListByCampaignAsync(
        Guid tenantId,
        Guid campaignId,
        int page,
        int size,
        CancellationToken ct = default
    ) => throw new NotSupportedException();

    /// <summary>Última llamada a <see cref="ListRecentAsync"/> (oficina, tope ya recortado, ahora).</summary>
    public (Guid TenantId, int Take, DateTime NowUtc)? LastRecentRequest { get; private set; }

    public Task<RecentCampaignRunsResponse> ListRecentAsync(
        Guid tenantId,
        int take,
        DateTime nowUtc,
        CancellationToken ct = default
    )
    {
        LastRecentRequest = (tenantId, take, nowUtc);
        return Task.FromResult(new RecentCampaignRunsResponse([], null));
    }

    public Task AddAsync(CampaignRun run, CancellationToken ct = default)
    {
        Runs.Add(run);
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<StaleRunRef>> ListStaleDispatchingAsync(
        DateTime createdBeforeUtc,
        int batchSize,
        CancellationToken ct = default
    ) =>
        Task.FromResult<IReadOnlyList<StaleRunRef>>(
            Runs.Where(r => r.Status == CampaignRunStatus.Dispatching && r.CreatedAtUtc < createdBeforeUtc)
                .Take(batchSize)
                .Select(r => new StaleRunRef(r.TenantId, r.Id))
                .ToList()
        );

    /// <summary>Agendado de runs que no están en <see cref="Runs"/> (solo se conoce su ScheduleId).</summary>
    public Dictionary<Guid, Guid> ScheduleIdByRun { get; } = [];

    public Task<IReadOnlyList<StaleRunRef>> ListCreatedBeforeAsync(
        DateTime createdBeforeUtc,
        int batchSize,
        CancellationToken ct = default
    ) =>
        Task.FromResult<IReadOnlyList<StaleRunRef>>(
            Runs.Where(r => r.Status == CampaignRunStatus.Created && r.CreatedAtUtc < createdBeforeUtc)
                .Take(batchSize)
                .Select(r => new StaleRunRef(r.TenantId, r.Id))
                .ToList()
        );

    public Task<bool> ExistsAsync(Guid tenantId, Guid runId, CancellationToken ct = default) =>
        Task.FromResult(
            ScheduleIdByRun.ContainsKey(runId) || Runs.Exists(r => r.TenantId == tenantId && r.Id == runId)
        );

    public Task<Guid?> GetScheduleIdAsync(Guid tenantId, Guid runId, CancellationToken ct = default) =>
        Task.FromResult(
            ScheduleIdByRun.TryGetValue(runId, out var scheduleId)
                ? scheduleId
                : Runs.Find(r => r.TenantId == tenantId && r.Id == runId)?.ScheduleId
        );

    /// <summary>Veces que una apertura con Push o In-App tomó el candado de la oficina.</summary>
    public int OpeningLocks { get; private set; }

    public Task LockFreeChannelOpeningsAsync(Guid tenantId, CancellationToken ct = default)
    {
        OpeningLocks++;
        return Task.CompletedTask;
    }

    // Misma regla que el repositorio de EF: abiertos con alguna unidad Push o In-App que sale.
    public Task<int> CountOpenFreeChannelRunsAsync(Guid tenantId, CancellationToken ct = default) =>
        Task.FromResult(
            Runs.Count(r =>
                r.TenantId == tenantId
                && r.Status is CampaignRunStatus.Created or CampaignRunStatus.Dispatching
                && r.Recipients.Any(x =>
                    x.Channel is CampaignChannel.Push or CampaignChannel.InApp && x.State != DispatchState.Skipped
                )
            )
        );

    public Task<
        IReadOnlyDictionary<string, TaxVision.Campaigns.Domain.FreeChannels.RecipientSendCount>
    > CountRecentSendsAsync(
        Guid tenantId,
        CampaignChannel channel,
        IReadOnlyCollection<string> contactRefs,
        TaxVision.Campaigns.Domain.FreeChannels.FrequencyWindow window,
        CancellationToken ct = default
    ) =>
        Task.FromResult<IReadOnlyDictionary<string, TaxVision.Campaigns.Domain.FreeChannels.RecipientSendCount>>(
            Runs.Where(r => r.TenantId == tenantId && r.CreatedAtUtc >= window.SevenDaysStartUtc)
                .SelectMany(r => r.Recipients.Select(x => (Run: r, Unit: x)))
                .Where(p =>
                    p.Unit.Channel == channel
                    && contactRefs.Contains(p.Unit.ContactRef)
                    && p.Unit.State is not (DispatchState.Skipped or DispatchState.Failed or DispatchState.Unknown)
                )
                .GroupBy(p => p.Unit.ContactRef)
                .ToDictionary(
                    g => g.Key,
                    g => new TaxVision.Campaigns.Domain.FreeChannels.RecipientSendCount(
                        g.Count(p => p.Run.CreatedAtUtc >= window.TodayStartUtc),
                        g.Count()
                    )
                )
        );

    public Task<PushTokenOutcomes> CountPushTokenOutcomesAsync(
        Guid tenantId,
        Guid runId,
        CancellationToken ct = default
    )
    {
        var units = Runs.Where(r => r.TenantId == tenantId && r.Id == runId)
            .SelectMany(r => r.Recipients)
            .Where(x => x.Channel == CampaignChannel.Push && x.State != DispatchState.Skipped)
            .ToList();
        return Task.FromResult(new PushTokenOutcomes(units.Count, units.Count(x => x.Reason == "token_invalid")));
    }

    public Task<IReadOnlyDictionary<CampaignChannel, int>> CountAcceptedFreeChannelUnitsAsync(
        Guid tenantId,
        Guid runId,
        CancellationToken ct = default
    ) =>
        Task.FromResult<IReadOnlyDictionary<CampaignChannel, int>>(
            Runs.Where(r => r.TenantId == tenantId && r.Id == runId)
                .SelectMany(r => r.Recipients)
                .Where(x =>
                    x.Channel is CampaignChannel.Push or CampaignChannel.InApp
                    && x.State is DispatchState.Accepted or DispatchState.Delivered
                )
                .GroupBy(x => x.Channel)
                .ToDictionary(g => g.Key, g => g.Count())
        );
}

/// <summary>Wallet que autoriza por defecto y anota cada referencia reservada.</summary>
internal sealed class FakeWalletSpendClient : IWalletSpendClient
{
    public List<Guid> ReservedReferences { get; } = [];

    public string? LastCallerBearerToken { get; private set; }

    public string? LastDescription { get; private set; }

    public Guid? LastRequestedByUserId { get; private set; }

    /// <summary>Unidades cobrables de la última reserva.</summary>
    public WalletUnitCounts? LastUnits { get; private set; }

    public WalletReserveResult ReserveResult { get; set; } = new(true, true, 0, 0, 0, "USD");

    /// <summary>Corre dentro de la reserva, para mirar qué había confirmado en ese momento.</summary>
    public Action? OnReserve { get; set; }

    public Task<WalletReserveResult> ReserveAsync(
        Guid tenantId,
        string referenceType,
        Guid referenceId,
        WalletUnitCounts units,
        string? callerBearerToken,
        string? description = null,
        Guid? requestedByUserId = null,
        CancellationToken ct = default
    )
    {
        ReservedReferences.Add(referenceId);
        LastUnits = units;
        LastCallerBearerToken = callerBearerToken;
        LastDescription = description;
        LastRequestedByUserId = requestedByUserId;
        OnReserve?.Invoke();
        return Task.FromResult(ReserveResult);
    }

    public List<(Guid ReferenceId, int ConsumedUnits)> Settlements { get; } = [];

    public Task SettleAsync(
        Guid tenantId,
        string referenceType,
        Guid referenceId,
        int consumedUnits,
        CancellationToken ct = default
    )
    {
        Settlements.Add((referenceId, consumedUnits));
        return Task.CompletedTask;
    }
}

/// <summary>Corre en línea los pasos del arranque que en producción invoca Wolverine, cada uno con su unidad.</summary>
internal static class TestRunFlow
{
    public static void Route(
        FakeMessageBus bus,
        FakeCampaignRunRepository runs,
        FakeCampaignRepository campaigns,
        FakeCampaignScheduleRepository schedules,
        FakeUnitOfWork unitOfWork,
        // Guardia de Push/In-App de la prueba; sin ella, la de por defecto (Measure).
        Func<TaxVision.Campaigns.Application.FreeChannels.FreeChannelGuard>? freeChannels = null,
        // Cuota con la que se retoma el despacho; sin ella, la de plataforma sobre el mismo libro de la apertura.
        Func<TaxVision.Campaigns.Application.FreeChannels.FreeChannelQuota>? quota = null
    )
    {
        var ledger = new InMemoryQuotaLedger();
        bus.OnInvoke = async message =>
            message switch
            {
                OpenCampaignRunCommand open => await OpenCampaignRunHandler.Handle(
                    open,
                    runs,
                    schedules,
                    unitOfWork,
                    UnknownOfficeZone.Instance,
                    freeChannels?.Invoke()
                        ?? TestFreeChannelGuard.Create(runs, quota: TestFreeChannelQuota.Create(ledger)),
                    bus,
                    CancellationToken.None
                ),
                ApplyCampaignRunFundingCommand apply => await ApplyCampaignRunFundingHandler.Handle(
                    apply,
                    runs,
                    new CampaignRunDispatcher(
                        campaigns,
                        new FakeSenderProfileRepository(),
                        new FakeFreeChannelLimitsReader(
                            TestFreeChannelGuard.Limits(
                                TaxVision.Campaigns.Domain.FreeChannels.FreeChannelsMode.Measure
                            )
                        ),
                        quota?.Invoke() ?? TestFreeChannelQuota.Create(ledger)
                    ),
                    schedules,
                    unitOfWork,
                    bus,
                    NullLogger<CampaignRun>.Instance,
                    CancellationToken.None
                ),
                DeferScheduledSlotCommand defer => await DeferScheduledSlotHandler.Handle(
                    defer,
                    schedules,
                    unitOfWork,
                    CancellationToken.None
                ),
                PauseMissedSlotCommand missed => await PauseMissedSlotHandler.Handle(
                    missed,
                    schedules,
                    campaigns,
                    unitOfWork,
                    bus,
                    CancellationToken.None
                ),
                SkipScheduledSlotCommand skip => await SkipScheduledSlotHandler.Handle(
                    skip,
                    schedules,
                    unitOfWork,
                    UnknownOfficeZone.Instance,
                    CancellationToken.None
                ),
                _ => throw new NotSupportedException(message.GetType().Name),
            };
    }
}

/// <summary>Oficina sin zona conocida: los agendados no se anclan (comportamiento de antes).</summary>
internal sealed class UnknownOfficeZone : TaxVision.Campaigns.Application.Scheduling.Abstractions.IOfficeTimeZone
{
    public static readonly UnknownOfficeZone Instance = new();

    public Task<BuildingBlocks.TimeZones.ResolvedTimeZone> ResolveAsync(Guid tenantId, CancellationToken ct) =>
        Task.FromResult(BuildingBlocks.TimeZones.ResolvedTimeZone.Resolve(null));
}

internal sealed class FakeSenderProfileRepository : ISenderProfileRepository
{
    public Task<SenderProfile?> GetByIdAsync(Guid tenantId, Guid id, CancellationToken ct = default) =>
        Task.FromResult<SenderProfile?>(null);

    public Task<IReadOnlyList<SenderProfile>> GetManyByIdsAsync(
        Guid tenantId,
        IReadOnlyCollection<Guid> ids,
        CancellationToken ct = default
    ) => Task.FromResult<IReadOnlyList<SenderProfile>>([]);

    public Task<PagedResult<SenderProfile>> ListAsync(
        Guid tenantId,
        CampaignChannel? channel,
        int page,
        int size,
        CancellationToken ct = default
    ) => throw new NotSupportedException();

    public Task AddAsync(SenderProfile sender, CancellationToken ct = default) => Task.CompletedTask;
}

internal sealed class FakeCampaignCustomerAssignmentReader : ICampaignCustomerAssignmentReader
{
    public Task<IReadOnlyCollection<Guid>> GetAssignedCustomerIdsAsync(
        Guid tenantId,
        Guid userId,
        CancellationToken ct = default
    ) => Task.FromResult<IReadOnlyCollection<Guid>>([]);
}
