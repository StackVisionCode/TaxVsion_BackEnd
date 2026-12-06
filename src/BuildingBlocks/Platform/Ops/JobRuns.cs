using System.Text.Json.Serialization;

namespace BuildingBlocks.Platform.Ops;

/// <summary>Resultado de una corrida de job.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<JobRunOutcome>))]
public enum JobRunOutcome
{
    Succeeded,
    Failed,
}

/// <summary>
/// V2-F8-L01: última corrida de un job de un servicio. Solo metadatos: nombre, tiempos, resultado y un código de
/// error (el tipo de la excepción), nunca el mensaje ni datos de oficinas.
/// </summary>
public sealed record JobRunSnapshot(
    string Service,
    string Job,
    DateTimeOffset LastStartedAtUtc,
    DateTimeOffset LastFinishedAtUtc,
    long DurationMs,
    JobRunOutcome Outcome,
    string? ErrorCode,
    int ConsecutiveFailures,
    DateTimeOffset? LastSucceededAtUtc
);

/// <summary>Dónde se guarda la última corrida (Redis con caducidad). Lo implementa la infraestructura.</summary>
public interface IJobRunStore
{
    Task<JobRunSnapshot?> GetAsync(string service, string job, CancellationToken ct = default);

    Task SaveAsync(JobRunSnapshot snapshot, TimeSpan timeToLive, CancellationToken ct = default);

    Task<IReadOnlyList<JobRunSnapshot>> ListAsync(CancellationToken ct = default);
}

/// <summary>Registra la corrida de un job. Nunca lanza: un fallo al registrar no tumba el job.</summary>
public interface IJobRunRecorder
{
    Task RecordAsync(
        string job,
        DateTimeOffset startedAtUtc,
        JobRunOutcome outcome,
        string? errorCode,
        CancellationToken ct = default
    );
}

/// <summary>Claves de Redis compartidas entre el servicio que escribe y el Gateway que lee.</summary>
public static class JobRunKeys
{
    public static readonly TimeSpan TimeToLive = TimeSpan.FromDays(30);

    public const string IndexKey = "taxvision:ops:jobs:index";

    public static string For(string service, string job) => $"taxvision:ops:jobs:{service}:{job}";

    public static string IndexMember(string service, string job) => $"{service}|{job}";

    public static bool TryParseIndexMember(string member, out string service, out string job)
    {
        var parts = member.Split('|', 2);
        service = parts[0];
        job = parts.Length == 2 ? parts[1] : string.Empty;
        return parts.Length == 2 && service.Length > 0 && job.Length > 0;
    }
}
