using Microsoft.Extensions.Logging;
using TaxVision.Campaigns.Application.Campaigns.Channels;
using TaxVision.Campaigns.Application.ChannelControl.Abstractions;
using TaxVision.Campaigns.Application.FreeChannels;
using TaxVision.Campaigns.Application.FreeChannels.Abstractions;
using TaxVision.Campaigns.Application.Runs.Abstractions;
using TaxVision.Campaigns.Application.Scheduling.Abstractions;
using TaxVision.Campaigns.Domain.Campaigns;
using TaxVision.Campaigns.Domain.ChannelControl;
using TaxVision.Campaigns.Domain.FreeChannels;
using TaxVision.Campaigns.Domain.Runs;

namespace TaxVision.Campaigns.Tests.Fakes;

/// <summary>Controles de canal en memoria.</summary>
internal sealed class FakeCampaignChannelControlRepository : ICampaignChannelControlRepository
{
    public List<CampaignChannelControl> Controls { get; } = [];

    public Task<CampaignChannelControl?> GetAsync(Guid tenantId, CampaignChannel channel, CancellationToken ct) =>
        Task.FromResult(Controls.Find(c => c.TenantId == tenantId && c.Channel == channel));

    public Task<CampaignChannelControl?> GetWithHistoryAsync(
        Guid tenantId,
        CampaignChannel channel,
        CancellationToken ct
    ) => GetAsync(tenantId, channel, ct);

    public Task<IReadOnlyList<CampaignChannelControl>> ListAsync(Guid tenantId, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<CampaignChannelControl>>(Controls.Where(c => c.TenantId == tenantId).ToList());

    public Task<IReadOnlyList<CampaignChannelControl>> ListRestrictedAsync(CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<CampaignChannelControl>>(
            Controls
                .Where(c =>
                    c.State
                        is CampaignChannelState.TemporarilyThrottled
                            or CampaignChannelState.SuspendedForAbuse
                            or CampaignChannelState.AdministrativelyDisabled
                )
                .ToList()
        );

    public Task AddAsync(CampaignChannelControl control, CancellationToken ct)
    {
        Controls.Add(control);
        return Task.CompletedTask;
    }
}

/// <summary>Reloj fijo para las horas silenciosas y las ventanas del tope.</summary>
internal sealed class FixedClock(DateTime utcNow) : TimeProvider
{
    public DateTime UtcNow { get; set; } = utcNow;

    public override DateTimeOffset GetUtcNow() => new(UtcNow, TimeSpan.Zero);
}

/// <summary>Guarda los mensajes del log para comprobar lo que mide el modo <c>Measure</c>.</summary>
internal sealed class ListLogger<T> : ILogger<T>
{
    public List<string> Messages { get; } = [];

    public IDisposable? BeginScope<TState>(TState state)
        where TState : notnull => null;

    public bool IsEnabled(LogLevel logLevel) => true;

    public void Log<TState>(
        LogLevel logLevel,
        EventId eventId,
        TState state,
        Exception? exception,
        Func<TState, Exception?, string> formatter
    ) => Messages.Add(formatter(state, exception));
}

/// <summary>Oficina en Nueva York: las horas silenciosas y las ventanas se miden en su hora local.</summary>
internal sealed class NewYorkOfficeZone : IOfficeTimeZone
{
    public static readonly NewYorkOfficeZone Instance = new();

    public Task<BuildingBlocks.TimeZones.ResolvedTimeZone> ResolveAsync(Guid tenantId, CancellationToken ct) =>
        Task.FromResult(BuildingBlocks.TimeZones.ResolvedTimeZone.Resolve("America/New_York"));
}

/// <summary>Arma la guardia de canales gratuitos sobre los dobles de cada prueba.</summary>
internal static class TestFreeChannelGuard
{
    public static FreeChannelLimits Limits(FreeChannelsMode mode) => TestPolicies.Default(mode).Limits;

    // Mediodía en Nueva York y en UTC: fuera de las horas silenciosas.
    public static readonly DateTime Noon = new(2026, 11, 18, 17, 0, 0, DateTimeKind.Utc);

    public static FreeChannelGuard Create(
        ICampaignRunRepository runs,
        ICampaignChannelControlRepository? controls = null,
        FreeChannelsMode mode = FreeChannelsMode.Measure,
        IOfficeTimeZone? zone = null,
        TimeProvider? clock = null,
        ILogger<FreeChannelGuard>? logger = null,
        bool pushEnabled = true,
        FreeChannelLimits? limits = null,
        bool inAppEnabled = true,
        FreeChannelEntitlements? entitlements = null,
        FreeChannelQuota? quota = null
    ) =>
        new(
            runs,
            controls ?? new FakeCampaignChannelControlRepository(),
            zone ?? UnknownOfficeZone.Instance,
            TestChannels.Availability(pushEnabled, inAppEnabled),
            new FakeFreeChannelLimitsReader(limits ?? Limits(mode)),
            new FakeFreeChannelEntitlementsReader(entitlements),
            quota ?? TestFreeChannelQuota.Create(entitlements: entitlements, mode: mode, clock: clock, zone: zone),
            clock ?? new FixedClock(Noon),
            logger ?? new ListLogger<FreeChannelGuard>()
        );
}

/// <summary>Política de plataforma en memoria, con la misma regla de "sin fila = valores aprobados".</summary>
internal sealed class FakeFreeChannelPolicyRepository : IFreeChannelPolicyRepository
{
    public List<FreeChannelPolicy> Policies { get; } = [];

    /// <summary>Lecturas de la política para la caché.</summary>
    public int LimitReads { get; private set; }

    public Task<FreeChannelPolicy?> GetAsync(CancellationToken ct) => Task.FromResult(Policies.FirstOrDefault());

    public Task<FreeChannelLimits?> GetLimitsAsync(CancellationToken ct)
    {
        LimitReads++;
        return Task.FromResult(Policies.FirstOrDefault()?.Limits);
    }

    public Task<IReadOnlyList<FreeChannelPolicyChange>> ListChangesAsync(int take, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<FreeChannelPolicyChange>>(
            Policies.SelectMany(p => p.Changes).OrderByDescending(c => c.AtUtc).Take(take).ToList()
        );

    public Task AddAsync(FreeChannelPolicy policy, CancellationToken ct)
    {
        Policies.Add(policy);
        return Task.CompletedTask;
    }
}

/// <summary>Lector fijo de la política (sin caché).</summary>
internal sealed class FakeFreeChannelLimitsReader(FreeChannelLimits limits) : IFreeChannelLimitsReader
{
    public Task<FreeChannelLimits> GetAsync(CancellationToken ct) => Task.FromResult(limits);

    public void Invalidate() { }
}

/// <summary>Interruptores de Push e In-App de las pruebas, leídos de la política como en producción.</summary>
internal static class TestChannels
{
    public static CampaignChannelAvailability Availability(bool pushEnabled = true, bool inAppEnabled = true) =>
        new(
            new FakeFreeChannelLimitsReader(
                TestPolicies.Default().Limits with
                {
                    PushEnabled = pushEnabled,
                    InAppEnabled = inAppEnabled,
                }
            )
        );
}

/// <summary>Política de plataforma de las pruebas: la aprobada, en el modo que pide cada una.</summary>
internal static class TestPolicies
{
    public static FreeChannelPolicy Default(FreeChannelsMode mode = FreeChannelsMode.Measure)
    {
        var policy = FreeChannelPolicy.CreateDefault(TestFreeChannelGuard.Noon);
        if (mode == FreeChannelsMode.Enforce)
            policy.StartEnforcing("test", Guid.NewGuid(), TestFreeChannelGuard.Noon);
        return policy;
    }
}

/// <summary>Runs de Push o In-App ya cerrados o abiertos, con la fecha que pide cada prueba.</summary>
internal static class FreeChannelRuns
{
    public static CampaignRun Closed(Guid tenantId, string contactRef, DateTime createdAtUtc, CampaignChannel channel)
    {
        var run = CampaignRun
            .Start(
                tenantId,
                Guid.NewGuid(),
                Guid.NewGuid(),
                "Manual",
                [new RunRecipientDraft(contactRef, channel, null, null)]
            )
            .Value;
        run.MarkFundsReserved();
        var unit = run.Recipients.Single();
        run.MarkDispatched(unit.Id);
        run.ApplyResult(unit.DispatchId, DispatchOutcome.Accepted, null, null);
        return Dated(run, createdAtUtc);
    }

    public static CampaignRun Open(Guid tenantId, string contactRef, CampaignChannel channel) =>
        CampaignRun
            .Start(
                tenantId,
                Guid.NewGuid(),
                Guid.NewGuid(),
                "Manual",
                [new RunRecipientDraft(contactRef, channel, null, null)]
            )
            .Value;

    private static CampaignRun Dated(CampaignRun run, DateTime createdAtUtc)
    {
        typeof(CampaignRun).GetProperty(nameof(CampaignRun.CreatedAtUtc))!.SetValue(run, createdAtUtc);
        return run;
    }
}
