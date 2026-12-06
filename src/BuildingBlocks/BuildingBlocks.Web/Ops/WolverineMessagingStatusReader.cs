using System.Data.Common;
using BuildingBlocks.Platform.Ops;
using Microsoft.Extensions.Options;
using Wolverine.RDBMS;
using Wolverine.Runtime;

namespace BuildingBlocks.Web.Ops;

/// <summary>
/// Lee las tablas de Wolverine del servicio (SQL Server) con consultas de solo lectura: conteos, antigüedad del más
/// viejo y los últimos mensajes de la cola de errores por id y tipo. Nunca lee <c>body</c> ni el texto de la excepción.
/// La antigüedad del outbox sale de <c>timestamp</c> si la columna existe; la del inbox Wolverine no la guarda (null).
/// </summary>
internal sealed class WolverineMessagingStatusReader(IWolverineRuntime runtime, IOptions<PlatformOpsOptions> options)
    : IMessagingStatusReader
{
    public async Task<MessagingStatusResponse> ReadAsync(CancellationToken ct = default)
    {
        var settings = options.Value;
        var capturedAt = DateTimeOffset.UtcNow;
        if (runtime.Storage is not IMessageDatabase database)
            return await FromCountsAsync(settings.ServiceName, capturedAt);

        var schema = Quote(database.SchemaName);
        var limit = Math.Clamp(settings.RecentDeadLettersLimit, 1, 500);
        await using var connection = await database.DataSource.OpenConnectionAsync(ct);
        await using var command = connection.CreateCommand();
        var outgoing = $"{schema}.[wolverine_outgoing_envelopes]";
        var outgoingLiteral = outgoing.Replace("'", "''", StringComparison.Ordinal);
        // La columna timestamp (default getutcdate()) existe en las bases de la flota pero no en un esquema nuevo de
        // Wolverine 6: sin ella la antigüedad del outbox sale null. EXEC evita el error de compilación del lote.
        command.CommandText = $"""
            IF COL_LENGTH(N'{outgoingLiteral}', 'timestamp') IS NOT NULL
                EXEC(N'SELECT COUNT_BIG(*), DATEDIFF_BIG(SECOND, MIN([timestamp]), SYSDATETIMEOFFSET()) FROM {outgoingLiteral};');
            ELSE
                SELECT COUNT_BIG(*), CAST(NULL AS bigint) FROM {outgoing};
            SELECT COALESCE(SUM(CASE WHEN [status] = 'Incoming' THEN 1 ELSE 0 END), 0),
                   COALESCE(SUM(CASE WHEN [status] = 'Scheduled' THEN 1 ELSE 0 END), 0)
              FROM {schema}.[wolverine_incoming_envelopes];
            SELECT COUNT_BIG(*), DATEDIFF_BIG(SECOND, MIN([sent_at]), SYSDATETIMEOFFSET())
              FROM {schema}.[wolverine_dead_letters];
            SELECT [message_type], [exception_type], COUNT_BIG(*), MIN([sent_at])
              FROM {schema}.[wolverine_dead_letters]
             GROUP BY [message_type], [exception_type];
            SELECT TOP ({limit}) [id], [message_type], [exception_type], [sent_at], [replayable]
              FROM {schema}.[wolverine_dead_letters]
             ORDER BY [sent_at] DESC;
            """;

        await using var reader = await command.ExecuteReaderAsync(ct);
        var outbox = await ReadQueueAsync(reader, ct);

        await reader.NextResultAsync(ct);
        await reader.ReadAsync(ct);
        var inbox = new MessageQueueStatus(ToInt(reader.GetValue(0)), null);
        var scheduled = ToInt(reader.GetValue(1));

        await reader.NextResultAsync(ct);
        var deadLetters = await ReadQueueAsync(reader, ct);

        await reader.NextResultAsync(ct);
        var types = new List<DeadLetterTypeCount>();
        while (await reader.ReadAsync(ct))
            types.Add(
                new DeadLetterTypeCount(
                    StringOrEmpty(reader, 0),
                    StringOrNull(reader, 1),
                    ToInt(reader.GetValue(2)),
                    DateOrNull(reader, 3)
                )
            );

        await reader.NextResultAsync(ct);
        var recent = new List<DeadLetterEntry>();
        while (await reader.ReadAsync(ct))
            recent.Add(
                new DeadLetterEntry(
                    reader.GetGuid(0),
                    StringOrEmpty(reader, 1),
                    StringOrNull(reader, 2),
                    DateOrNull(reader, 3),
                    !reader.IsDBNull(4) && reader.GetBoolean(4)
                )
            );

        return new MessagingStatusResponse(
            settings.ServiceName,
            capturedAt,
            outbox,
            inbox,
            scheduled,
            deadLetters,
            types.OrderByDescending(t => t.Count).ToList(),
            recent
        );
    }

    // Sin base relacional (pruebas o almacén en memoria): solo los conteos que da Wolverine.
    private async Task<MessagingStatusResponse> FromCountsAsync(string service, DateTimeOffset capturedAt)
    {
        var counts = await runtime.Storage.Admin.FetchCountsAsync();
        return new MessagingStatusResponse(
            service,
            capturedAt,
            new MessageQueueStatus(counts.Outgoing, null),
            new MessageQueueStatus(counts.Incoming, null),
            counts.Scheduled,
            new MessageQueueStatus(counts.DeadLetter, null),
            [],
            []
        );
    }

    private static async Task<MessageQueueStatus> ReadQueueAsync(DbDataReader reader, CancellationToken ct)
    {
        await reader.ReadAsync(ct);
        var count = ToInt(reader.GetValue(0));
        long? age = reader.IsDBNull(1) ? null : Math.Max(0, Convert.ToInt64(reader.GetValue(1)));
        return new MessageQueueStatus(count, count == 0 ? null : age);
    }

    private static int ToInt(object value) => value is DBNull ? 0 : (int)Math.Min(int.MaxValue, Convert.ToInt64(value));

    private static string StringOrEmpty(DbDataReader reader, int i) =>
        reader.IsDBNull(i) ? string.Empty : reader.GetString(i);

    private static string? StringOrNull(DbDataReader reader, int i) => reader.IsDBNull(i) ? null : reader.GetString(i);

    private static DateTimeOffset? DateOrNull(DbDataReader reader, int i) =>
        reader.IsDBNull(i) ? null : reader.GetFieldValue<DateTimeOffset>(i);

    private static string Quote(string schema) => $"[{schema.Replace("]", "]]", StringComparison.Ordinal)}]";
}
