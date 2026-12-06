using BuildingBlocks.Infrastructure.Hosting;
using BuildingBlocks.Platform.Ops;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using TaxVision.Customer.Application.Abstractions;
using TaxVision.Customer.Domain.Imports;
using TaxVision.Customer.Infrastructure.Persistence;

namespace TaxVision.Customer.Infrastructure.Imports;

/// <summary>
/// Purga jobs de import en estados terminales con mas de N dias (default 90) y sus filas
/// asociadas. Tambien reintenta el borrado del archivo remoto en CloudStorage por si
/// FinishAttemptAsync no llego a hacerlo (fallo de red, crash mid-flight) — defense-in-depth,
/// un archivo ya borrado simplemente responde NotFound. Corre diario a las 03:00 UTC.
/// </summary>
internal sealed class CustomerImportCleanupHostedService(
    IServiceScopeFactory scopeFactory,
    IConfiguration config,
    IHostApplicationLifetime lifetime,
    ILogger<CustomerImportCleanupHostedService> logger,
    IJobRunRecorder? recorder = null,
    TimeProvider? clock = null
) : BackgroundService
{
    /// <summary>Nombre del job en el registro de corridas (V2-F8-L02).</summary>
    public const string JobName = "customer-import-cleanup";

    private static readonly TimeSpan DailyInterval = TimeSpan.FromHours(24);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Reemplaza el delay fijo de 2 minutos anterior (asumía que era tiempo suficiente para
        // que cloudstorage-api ya estuviera arriba, sin garantía real): espera a que el host
        // completo termine de arrancar antes de la primera purga, que llama a
        // ICustomerImportCloudStorageClient.DeleteAsync (mismo tipo de carrera de arranque de
        // contenedores que TemplateWarmupService en Scribe).
        await lifetime.WaitForApplicationStartedAsync(stoppingToken);

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await (recorder ?? NullJobRunRecorder.Instance).RunRecordedAsync(
                    JobName,
                    clock ?? TimeProvider.System,
                    PurgeOnceAsync,
                    stoppingToken
                );
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Customer import cleanup iteration failed");
            }

            try
            {
                await Task.Delay(DailyInterval, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    internal async Task PurgeOnceAsync(CancellationToken ct)
    {
        var keepDays = config.GetValue<int?>("CustomerImport:ReportRetentionDays") ?? 90;
        var cutoff = DateTime.UtcNow.AddDays(-keepDays);

        await using var scope = scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<CustomerDbContext>();
        var cloudStorage = scope.ServiceProvider.GetRequiredService<ICustomerImportCloudStorageClient>();

        // RBAC Fase 5 — purga deliberadamente cross-tenant (recorre TODOS los tenants en cada
        // corrida diaria); IgnoreQueryFilters() explícito en todas las queries de este método.
        var oldAttempts = await db
            .CustomerImportAttempts.IgnoreQueryFilters()
            .Where(a =>
                a.CreatedAtUtc < cutoff
                && (
                    a.Status == ImportStatus.Completed
                    || a.Status == ImportStatus.Failed
                    || a.Status == ImportStatus.Canceled
                )
            )
            .Select(a => new { a.Id, a.TenantId })
            .ToListAsync(ct);

        if (oldAttempts.Count == 0)
        {
            logger.LogInformation("Cleanup: no import attempts older than {Days} days", keepDays);
            return;
        }

        var deletedAttempts = 0;
        var deletedRows = 0;
        foreach (var a in oldAttempts)
        {
            var deleteResult = await cloudStorage.DeleteAsync(a.TenantId, a.Id, ct);
            if (deleteResult.IsFailure)
                logger.LogDebug(
                    "Cleanup: CloudStorage delete for import {AttemptId} failed (likely already gone): {Error}",
                    a.Id,
                    deleteResult.Error.Message
                );

            // La FK no tiene cascade: filas y luego el intento, un intento por transacción.
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            deletedRows += await db
                .CustomerImportRows.IgnoreQueryFilters()
                .Where(r => r.CustomerImportAttemptId == a.Id)
                .ExecuteDeleteAsync(ct);
            deletedAttempts += await db
                .CustomerImportAttempts.IgnoreQueryFilters()
                .Where(x => x.Id == a.Id)
                .ExecuteDeleteAsync(ct);
            await tx.CommitAsync(ct);
        }

        logger.LogInformation(
            "Cleanup: removed {Attempts} import attempts and {Rows} rows older than {Days} days",
            deletedAttempts,
            deletedRows,
            keepDays
        );
    }
}
