using BuildingBlocks.Infrastructure.Hosting;
using BuildingBlocks.Persistence;
using BuildingBlocks.Platform.Ops;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TaxVision.Notification.Application.Directory;
using TaxVision.Notification.Application.Directory.Abstractions;
using TaxVision.Notification.Domain.Directory;

namespace TaxVision.Notification.Infrastructure.Directory;

/// <summary>
/// Repasa la lista completa de clientes —todos los tenants, con token de PlatformTenant— y hace
/// upsert de cada dirección.
///
/// <para>
/// <b>Por qué hacía falta.</b> El directorio se llenaba sólo por eventos, así que cubría lo ocurrido
/// desde que el consumer existe: los clientes anteriores nunca entraron y un evento perdido dejaba un
/// hueco permanente. El fallo era silencioso —el consumer del correo no encontraba la dirección,
/// salía sin error y el cliente no recibía nada—, y por eso pasó desapercibido hasta que se midió la
/// tabla y estaba vacía.
/// </para>
///
/// <para>
/// Idempotente: usa los mismos mutadores del dominio que el consumer de eventos, así que correrlo N
/// veces converge. Persiste por página para no dejar crecer el change-tracker.
/// </para>
/// </summary>
internal sealed class CustomerDirectoryReconciliationJob(
    IServiceProvider serviceProvider,
    ILogger<CustomerDirectoryReconciliationJob> logger,
    IJobRunRecorder? recorder = null,
    TimeProvider? clock = null
) : BackgroundService
{
    /// <summary>Nombre del job en el registro de corridas (V2-F8-L02).</summary>
    public const string JobName = "notification-customer-directory-reconciliation";

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var lifetime = serviceProvider.GetRequiredService<IHostApplicationLifetime>();
        await lifetime.WaitForApplicationStartedAsync(stoppingToken);

        var options = serviceProvider.GetRequiredService<IOptions<NotificationCustomerClientOptions>>().Value;
        if (!options.ReconciliationEnabled)
        {
            logger.LogInformation("CustomerDirectoryReconciliationJob disabled by config; not running.");
            return;
        }

        var interval = TimeSpan.FromHours(Math.Max(1, options.ReconciliationIntervalHours));
        var pageSize = Math.Max(1, options.ReconciliationPageSize);

        while (!stoppingToken.IsCancellationRequested)
        {
            await RunOnceSafeAsync(pageSize, stoppingToken);

            try
            {
                await Task.Delay(interval, stoppingToken);
            }
            catch (TaskCanceledException)
            {
                return;
            }
        }
    }

    private async Task RunOnceSafeAsync(int pageSize, CancellationToken ct)
    {
        try
        {
            await (recorder ?? NullJobRunRecorder.Instance).RunRecordedAsync(
                JobName,
                clock ?? TimeProvider.System,
                token => RunOnceAsync(pageSize, token),
                ct
            );
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "CustomerDirectoryReconciliationJob iteration failed.");
        }
    }

    private async Task RunOnceAsync(int pageSize, CancellationToken ct)
    {
        using var scope = serviceProvider.CreateScope();
        var client = scope.ServiceProvider.GetRequiredService<INotificationCustomerClient>();

        var page = 1;
        var written = 0;

        while (!ct.IsCancellationRequested)
        {
            var snapshotAtUtc = DateTime.UtcNow;
            var result = await client.ListAllForReconciliationAsync(page, pageSize, ct);
            if (result is null)
            {
                logger.LogWarning(
                    "CustomerDirectoryReconciliationJob aborted on page {Page} (Customer unreachable or unauthorized).",
                    page
                );
                return;
            }

            foreach (var contact in result.Items)
                written += await ReconcileContactAsync(contact, snapshotAtUtc, ct) ? 1 : 0;

            if (!result.HasMore)
                break;

            page++;
        }

        logger.LogInformation("CustomerDirectoryReconciliationJob wrote {Count} customer address(es).", written);
    }

    // Cada cliente en su propio scope y guardado: un choque con el consumer (índice único) descarta solo
    // ese cliente, no la página entera. La próxima corrida lo vuelve a intentar.
    private async Task<bool> ReconcileContactAsync(
        RemoteCustomerContact contact,
        DateTime snapshotAtUtc,
        CancellationToken ct
    )
    {
        using var scope = serviceProvider.CreateScope();
        var services = scope.ServiceProvider;
        try
        {
            var written = await UpsertAsync(
                services.GetRequiredService<ICustomerEmailDirectoryRepository>(),
                contact,
                ct
            );
            await CustomerContactPolicySnapshot.ApplyAsync(
                services.GetRequiredService<ICustomerContactPolicyRepository>(),
                services.GetRequiredService<ICustomerContactPolicySnapshotWriter>(),
                contact,
                snapshotAtUtc,
                ct
            );
            await services.GetRequiredService<IUnitOfWork>().SaveChangesAsync(ct);
            return written;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(
                ex,
                "CustomerDirectoryReconciliationJob skipped customer {CustomerId} of tenant {TenantId}.",
                contact.CustomerId,
                contact.TenantId
            );
            return false;
        }
    }

    internal static async Task<bool> UpsertAsync(
        ICustomerEmailDirectoryRepository repository,
        RemoteCustomerContact contact,
        CancellationToken ct
    )
    {
        var normalized = CustomerEmailDirectoryEntry.Normalize(contact.PrimaryEmail);
        var existing = await repository.GetByCustomerIdAsync(contact.TenantId, contact.CustomerId, ct);

        if (existing is not null)
        {
            existing.Reconcile(normalized, contact.DisplayName, contact.IsActive);
            return true;
        }

        // Sin dirección no se crea la fila: una entrada vacía haría creer que el cliente es
        // alcanzable y el envío fallaría en silencio en vez de saltarse el aviso con un motivo claro.
        if (normalized.Length == 0)
            return false;

        await repository.AddAsync(
            CustomerEmailDirectoryEntry.Create(
                contact.TenantId,
                contact.CustomerId,
                normalized,
                contact.DisplayName,
                isActive: contact.IsActive
            ),
            ct
        );
        return true;
    }
}
