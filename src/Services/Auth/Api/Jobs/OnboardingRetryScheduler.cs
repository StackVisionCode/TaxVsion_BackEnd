using BuildingBlocks.Infrastructure.Hosting;
using BuildingBlocks.Platform.Ops;
using TaxVision.Auth.Onboarding.Application.Failures;
using TaxVision.Auth.Onboarding.Application.Sagas.Services;

namespace TaxVision.Auth.Api.Jobs;

/// <summary>
/// PayFlow (Fase 17) — reintenta automáticamente los pasos de provisioning Transient
/// (<see cref="FailureClassifier"/>) con cadencia escalonada 5min/15min/1h. Tras agotar los 3
/// intentos, o si el fallo se reclasifica Permanent en el camino, pasa el onboarding a
/// ManualReview — "Permanent: sin retry, ManualReview inmediato" (plan Fase 17). Antes marca las
/// preparaciones que se quedaron paradas sin avisar, para que entren en esa misma cadencia.
/// <para>
/// Simplificación deliberada frente al plan original: no implementa el burst inmediato de Polly
/// (1s/5s/30s) a nivel de HttpClient antes de caer a este scheduler — el tick de 1 minuto ya
/// atrapa cualquier fallo transient dentro de una ventana corta, y añadir Polly a cada M2M
/// HttpClient de Onboarding queda para una iteración futura si el volumen real lo justifica.
/// </para></summary>
public sealed class OnboardingRetryScheduler(
    IServiceScopeFactory scopeFactory,
    IHostApplicationLifetime lifetime,
    ILogger<OnboardingRetryScheduler> logger,
    IJobRunRecorder? recorder = null,
    TimeProvider? clock = null
) : BackgroundService
{
    /// <summary>Nombre del job en el registro de corridas (V2-F8-L02).</summary>
    public const string JobName = "onboarding-retry";

    private static readonly TimeSpan Interval = TimeSpan.FromMinutes(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await lifetime.WaitForApplicationStartedAsync(stoppingToken);

        using var timer = new PeriodicTimer(Interval);
        do
        {
            try
            {
                await (recorder ?? NullJobRunRecorder.Instance).RunRecordedAsync(
                    JobName,
                    clock ?? TimeProvider.System,
                    TickAsync,
                    stoppingToken
                );
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Onboarding retry scheduler tick failed.");
            }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    private async Task TickAsync(CancellationToken ct)
    {
        await MarkStalledAsync(ct);

        using var scope = scopeFactory.CreateScope();
        var processor = scope.ServiceProvider.GetRequiredService<OnboardingRetryProcessor>();
        var (resumed, exhausted, checkedCount) = await processor.ProcessDueAsync(DateTime.UtcNow, ct);

        if (resumed > 0 || exhausted > 0)
            logger.LogInformation(
                "Onboarding retry scheduler: {Resumed} resumed, {Exhausted} sent to ManualReview, {Checked} checked.",
                resumed,
                exhausted,
                checkedCount
            );
    }

    private async Task MarkStalledAsync(CancellationToken ct)
    {
        using var scope = scopeFactory.CreateScope();
        var stalled = scope.ServiceProvider.GetRequiredService<OnboardingStalledProvisioningProcessor>();
        var marked = await stalled.MarkStalledAsync(DateTime.UtcNow, ct);

        if (marked > 0)
            logger.LogWarning("Onboarding retry scheduler: {Stalled} stalled sign-ups queued for a retry.", marked);
    }
}
