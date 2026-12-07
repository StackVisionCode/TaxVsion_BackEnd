using BuildingBlocks.Infrastructure.Hosting;
using BuildingBlocks.Platform.Ops;
using BuildingBlocks.Security;
using Microsoft.Extensions.Options;
using TaxVision.Postmaster.Application.Feedback;
using TaxVision.Postmaster.Application.Feedback.Commands.ReconcileDeliveryFeedback;
using TaxVision.Postmaster.Application.Feedback.Commands.ReconcileEngagementFeedback;
using TaxVision.Postmaster.Application.Sending.Commands.ReconcileUnknownOutcomes;
using TaxVision.Postmaster.Domain.ValueObjects;
using TaxVision.Postmaster.Infrastructure.Feedback;
using TaxVision.Postmaster.Infrastructure.Feedback.Smtp2Go;
using TaxVision.Postmaster.Infrastructure.Locking;
using TaxVision.Postmaster.Infrastructure.Persistence;
using Wolverine;

namespace TaxVision.Postmaster.Api.Jobs;

/// <summary>
/// Respaldo del webhook: cada <see cref="DeliveryFeedbackReconciliationOptions.IntervalMinutes"/> pregunta
/// al proveedor por los correos que siguen sin resultado y, después, por las aperturas y clics recientes.
/// Una sola réplica por vuelta.
/// </summary>
public sealed class DeliveryFeedbackReconciliationJob(
    IServiceScopeFactory scopeFactory,
    IHostApplicationLifetime lifetime,
    JobLeaderLock leaderLock,
    IOptions<DeliveryFeedbackReconciliationOptions> options,
    ILogger<DeliveryFeedbackReconciliationJob> logger,
    IJobRunRecorder? recorder = null,
    TimeProvider? clock = null
) : BackgroundService
{
    /// <summary>Nombre del job en el registro de corridas (V2-F8-L02).</summary>
    public const string JobName = "postmaster-delivery-feedback-reconciliation";

    private const string LeaderLockKey = "postmaster:feedback-reconciliation:leader";

    /// <summary>Más largo que una corrida completa (50 consultas a ~1/s + unas pocas páginas de aperturas).</summary>
    private static readonly TimeSpan LeaderLockTtl = TimeSpan.FromMinutes(10);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Invoca por bus: correr antes de que Wolverine arranque revienta.
        await lifetime.WaitForApplicationStartedAsync(stoppingToken);

        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(Math.Max(5, options.Value.IntervalMinutes)));
        do
        {
            await RunOnceSafeAsync(stoppingToken);
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    public static ReconcileDeliveryFeedbackCommand BuildDeliveryCommand(
        DeliveryFeedbackReconciliationOptions settings,
        DateTime now
    ) =>
        new(
            now.AddHours(-settings.GiveUpAfterHours),
            now.AddHours(-settings.ReconcileAfterHours),
            settings.MaxRecipientsPerRun,
            now,
            settings.ApplyBatchSize
        );

    /// <summary>Null = apagado: las aperturas y clics llegan solo por el webhook.</summary>
    public static ReconcileEngagementFeedbackCommand? BuildEngagementCommand(
        DeliveryFeedbackReconciliationOptions settings,
        DateTime now
    ) =>
        settings.EngagementEnabled
            ? new ReconcileEngagementFeedbackCommand(
                now.AddHours(-settings.EngagementLookbackHours),
                now,
                settings.MaxEngagementEventsPerRun,
                now,
                settings.ApplyBatchSize
            )
            : null;

    private bool _warnedPullDisabled;

    // En cada vuelta: la llave se puede guardar en la consola con el servicio en marcha. Sin ella no hay sondeo de
    // entregas, pero los envíos del buzón sin confirmar se reconcilian igual.
    private async Task<bool> PullIsEnabledAsync(CancellationToken ct)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        if (scope.ServiceProvider.GetService<Smtp2GoStoredApiKey>() is { } stored)
            await stored.RefreshAsync(
                scope.ServiceProvider.GetRequiredService<PostmasterDbContext>(),
                scope.ServiceProvider.GetRequiredService<ISecretProtector>(),
                ct
            );

        var capabilities = scope.ServiceProvider.GetRequiredService<IDeliveryFeedbackCapabilities>();
        if (capabilities.SupportsPull(FeedbackSource.Smtp2Go))
            return true;

        if (!_warnedPullDisabled)
            logger.LogWarning("Delivery feedback pull is disabled: no SMTP2GO API key. The webhook still works.");
        _warnedPullDisabled = true;
        return false;
    }

    /// <summary>SCR-PC: los envíos del buzón sin confirmar de las últimas 24 h, con tope por vuelta.</summary>
    public static ReconcileUnknownOutcomesCommand BuildUnknownOutcomesCommand(DateTime now) =>
        new(now.AddHours(-24), MaxUnknownOutcomesPerRun, now);

    private const int MaxUnknownOutcomesPerRun = 25;

    private async Task RunOnceSafeAsync(CancellationToken ct)
    {
        try
        {
            await (recorder ?? NullJobRunRecorder.Instance).RunRecordedAsync(
                JobName,
                clock ?? TimeProvider.System,
                RunOnceAsync,
                ct
            );
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "Delivery feedback reconciliation failed.");
        }
    }

    private async Task RunOnceAsync(CancellationToken ct)
    {
        await using var lease = await leaderLock.TryAcquireAsync(LeaderLockKey, LeaderLockTtl);
        if (lease is null)
            return;

        var settings = options.Value;
        var now = DateTime.UtcNow;
        await using var scope = scopeFactory.CreateAsyncScope();
        var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();
        if (await PullIsEnabledAsync(ct))
        {
            await bus.InvokeAsync<DeliveryFeedbackTally>(BuildDeliveryCommand(settings, now), ct);

            // Después de las entregas: si esto falla, los resultados de entrega ya quedaron aplicados.
            if (BuildEngagementCommand(settings, now) is { } engagement)
                await bus.InvokeAsync<DeliveryFeedbackTally>(engagement, ct);
        }

        await bus.InvokeAsync<int>(BuildUnknownOutcomesCommand(now), ct);
    }
}
