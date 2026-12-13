using System.Data.Common;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Wolverine.RDBMS;
using Wolverine.Runtime;

namespace BuildingBlocks.Web.Hosting;

/// <summary>Resultado de una pasada del relleno de caducidad.</summary>
public sealed record DeadLetterExpirationBackfillResult(
    bool TableFound,
    int WithoutExpiration,
    int PastRetention,
    int Updated
);

/// <summary>
/// CP-13 (D-114): los mensajes muertos guardados antes de D-41 no tienen caducidad y no se borran nunca. Les pone
/// <c>expires = sent_at + plazo</c>; la limpieza horaria de Wolverine borra las vencidas. Solo toca
/// <c>wolverine_dead_letters</c> y solo filas sin caducidad (repetirlo no cambia nada).
/// </summary>
public static class DeadLetterExpirationBackfill
{
    /// <summary>True (por defecto) = solo cuenta y lo deja en el log; false = pone la caducidad.</summary>
    public const string DryRunKey = "Wolverine:DeadLetterExpirationBackfill:DryRun";

    public const int BatchSize = 1000;

    public static async Task<DeadLetterExpirationBackfillResult> RunAsync(
        DbDataSource dataSource,
        string schema,
        TimeSpan retention,
        bool dryRun,
        CancellationToken cancellationToken = default
    )
    {
        var table = $"[{schema.Replace("]", "]]")}].[wolverine_dead_letters]";
        var seconds = (long)retention.TotalSeconds;
        // Sin fecha de envío cuenta desde hoy.
        const string from = "COALESCE(sent_at, SYSDATETIMEOFFSET())";

        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var count = connection.CreateCommand();
        count.CommandText = $"""
            IF OBJECT_ID(@table, N'U') IS NULL OR COL_LENGTH(@table, N'expires') IS NULL
                SELECT CAST(NULL AS int), CAST(NULL AS int);
            ELSE
                EXEC sp_executesql N'SELECT COUNT(*), COALESCE(SUM(CASE WHEN DATEADD(second, @seconds, {from}) < SYSDATETIMEOFFSET() THEN 1 ELSE 0 END), 0)
                    FROM {table.Replace("'", "''")} WHERE expires IS NULL', N'@seconds bigint', @seconds;
            """;
        AddParameter(count, "@table", table);
        AddParameter(count, "@seconds", seconds);

        int withoutExpiration,
            pastRetention;
        await using (var reader = await count.ExecuteReaderAsync(cancellationToken))
        {
            await reader.ReadAsync(cancellationToken);
            if (reader.IsDBNull(0))
                return new DeadLetterExpirationBackfillResult(false, 0, 0, 0);
            withoutExpiration = reader.GetInt32(0);
            pastRetention = reader.GetInt32(1);
        }

        if (dryRun || withoutExpiration == 0)
            return new DeadLetterExpirationBackfillResult(true, withoutExpiration, pastRetention, 0);

        // Por lotes para no bloquear la tabla mientras Wolverine escribe en ella.
        var updated = 0;
        while (true)
        {
            await using var update = connection.CreateCommand();
            update.CommandText =
                $"UPDATE TOP ({BatchSize}) {table} SET expires = DATEADD(second, @seconds, {from}) WHERE expires IS NULL";
            AddParameter(update, "@seconds", seconds);
            var rows = await update.ExecuteNonQueryAsync(cancellationToken);
            updated += rows;
            if (rows < BatchSize)
                break;
        }

        return new DeadLetterExpirationBackfillResult(true, withoutExpiration, pastRetention, updated);
    }

    private static void AddParameter(DbCommand command, string name, object value)
    {
        var parameter = command.CreateParameter();
        parameter.ParameterName = name;
        parameter.Value = value;
        command.Parameters.Add(parameter);
    }
}

/// <summary>Corre el relleno una vez al arrancar, sobre la base de mensajes de Wolverine del servicio.</summary>
public sealed class DeadLetterExpirationBackfillService(
    IWolverineRuntime runtime,
    IConfiguration configuration,
    IHostApplicationLifetime lifetime,
    ILogger<DeadLetterExpirationBackfillService> logger
) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Después del arranque: Wolverine ya creó o migró sus tablas.
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using (lifetime.ApplicationStarted.Register(() => started.TrySetResult()))
        using (stoppingToken.Register(() => started.TrySetCanceled()))
        {
            try
            {
                await started.Task;
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }

        var durability = runtime.Options.Durability;
        if (!durability.DeadLetterQueueExpirationEnabled || runtime.Storage is not IMessageDatabase database)
            return;

        var dryRun = configuration.GetValue(DeadLetterExpirationBackfill.DryRunKey, true);
        try
        {
            var result = await DeadLetterExpirationBackfill.RunAsync(
                database.DataSource,
                database.SchemaName,
                durability.DeadLetterQueueExpiration,
                dryRun,
                stoppingToken
            );
            if (!result.TableFound)
                logger.LogInformation("Dead letter expiration backfill skipped: no dead letter table with expires");
            else if (dryRun)
                logger.LogInformation(
                    "Dead letter expiration backfill (dry run): {Count} rows without expiration, {Expired} already past retention. Set {Key}=false to apply",
                    result.WithoutExpiration,
                    result.PastRetention,
                    DeadLetterExpirationBackfill.DryRunKey
                );
            else
                logger.LogInformation(
                    "Dead letter expiration backfill: {Updated} rows got an expiration, {Expired} already past retention",
                    result.Updated,
                    result.PastRetention
                );
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
        catch (Exception ex)
        {
            // No tumba el servicio: se reintenta en el próximo arranque.
            logger.LogWarning(ex, "Dead letter expiration backfill failed");
        }
    }
}
