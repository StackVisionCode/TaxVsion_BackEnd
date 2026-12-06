using BuildingBlocks.Infrastructure.Hosting;
using BuildingBlocks.Platform.Ops;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using TaxVision.Customer.Application.Customers.FiscalProfiles;
using TaxVision.Customer.Infrastructure.Observability;

namespace TaxVision.Customer.Infrastructure.Security;

// Refresca el censo de ciphertext fiscal por versión (B-9/X-9) para el gauge y el health check; si una lectura
// falla, el censo anterior sigue vigente. Es una agregación por tabla (GROUP BY), no descifra.
internal sealed class CustomerFiscalKeyVersionJob(
    IServiceScopeFactory scopeFactory,
    CustomerFiscalMetrics metrics,
    ILogger<CustomerFiscalKeyVersionJob> logger,
    IJobRunRecorder? recorder = null,
    TimeProvider? clock = null
) : BackgroundService
{
    /// <summary>Nombre del job en el registro de corridas (V2-F8-L02).</summary>
    public const string JobName = "customer-fiscal-key-version-census";

    private static readonly TimeSpan Interval = TimeSpan.FromMinutes(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await scopeFactory
            .CreateScope()
            .ServiceProvider.GetRequiredService<IHostApplicationLifetime>()
            .WaitForApplicationStartedAsync(stoppingToken);

        using var timer = new PeriodicTimer(Interval);
        do
        {
            try
            {
                await (recorder ?? NullJobRunRecorder.Instance).RunRecordedAsync(
                    JobName,
                    clock ?? TimeProvider.System,
                    RefreshOnceAsync,
                    stoppingToken
                );
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                logger.LogWarning(
                    ex,
                    "Customer fiscal key version census could not be refreshed; retrying on the next tick."
                );
            }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    private async Task RefreshOnceAsync(CancellationToken ct)
    {
        using var scope = scopeFactory.CreateScope();
        var store = scope.ServiceProvider.GetRequiredService<ICustomerFiscalCiphertextStore>();
        metrics.UpdateCiphertextVersions(await store.CountByKeyVersionAsync(ct));
    }
}
