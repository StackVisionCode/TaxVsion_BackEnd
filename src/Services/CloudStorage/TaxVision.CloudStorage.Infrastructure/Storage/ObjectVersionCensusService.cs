using Amazon.S3;
using BuildingBlocks.Platform.Ops;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TaxVision.CloudStorage.Application.Configuration;
using TaxVision.CloudStorage.Application.Storage;

namespace TaxVision.CloudStorage.Infrastructure.Storage;

/// <summary>
/// D-51 (F2-01): una vez por semana cuenta, por oficina, las versiones viejas y los archivos borrados que siguen en el
/// bucket principal, y lo deja en el log. Es solo una simulación: no borra nada. La regla de 30 días se pone cuando el
/// dueño apruebe el conteo.
/// </summary>
public sealed class ObjectVersionCensusService(
    IAmazonS3 s3,
    IOptions<CloudStorageOptions> options,
    ILogger<ObjectVersionCensusService> logger,
    IJobRunRecorder? recorder = null,
    TimeProvider? clock = null
) : BackgroundService
{
    public const string JobName = "cloudstorage-object-version-census";
    private static readonly TimeSpan FirstRunDelay = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan Interval = TimeSpan.FromDays(7);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await Task.Delay(FirstRunDelay, stoppingToken);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        await RunAsync(stoppingToken);
        using var timer = new PeriodicTimer(Interval);
        while (await timer.WaitForNextTickAsync(stoppingToken))
            await RunAsync(stoppingToken);
    }

    private async Task RunAsync(CancellationToken ct)
    {
        try
        {
            await (recorder ?? NullJobRunRecorder.Instance).RunRecordedAsync(
                JobName,
                clock ?? TimeProvider.System,
                CountOnceAsync,
                ct
            );
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception exception)
        {
            logger.LogError(exception, "Object version census failed.");
        }
    }

    public async Task CountOnceAsync(CancellationToken ct)
    {
        var bucket = options.Value.MainBucket;
        var census = new ObjectVersionCensus((clock ?? TimeProvider.System).GetUtcNow().UtcDateTime);
        string? key = null;
        var versions = new List<StoredObjectVersion>();

        // MinIO lista las versiones de cada clave juntas: se agrupan al vuelo, sin cargar el bucket entero.
        await foreach (var item in s3.ListAllVersionsAsync(bucket, null, ct))
        {
            // El marcador de borrado no guarda nada: la clave queda sin versión actual y cuenta como borrada.
            if (item.IsDeleteMarker == true || item.Key.EndsWith('/'))
                continue;
            if (key is not null && !string.Equals(key, item.Key, StringComparison.Ordinal))
            {
                census.AddKey(key, versions);
                versions = [];
            }
            key = item.Key;
            versions.Add(new StoredObjectVersion(item.IsLatest == true, item.Size ?? 0, ToUtc(item.LastModified)));
        }
        if (key is not null)
            census.AddKey(key, versions);

        Report(bucket, census.Offices);
    }

    private void Report(string bucket, IReadOnlyList<OfficeVersionCount> offices)
    {
        foreach (var office in offices)
            logger.LogInformation(
                "Version census (simulation) {Bucket} tenant {TenantId}: {OldVersions} old versions ({OldBytes} bytes), {DeletedVersions} versions of deleted files ({DeletedBytes} bytes).",
                bucket,
                office.TenantId?.ToString() ?? "outside-tenants",
                office.OldVersions,
                office.OldVersionBytes,
                office.DeletedObjectVersions,
                office.DeletedObjectBytes
            );
        logger.LogInformation(
            "Version census (simulation) {Bucket}: {Offices} offices, {OldVersions} old versions ({OldBytes} bytes), {DeletedVersions} versions of deleted files ({DeletedBytes} bytes). Nothing was deleted.",
            bucket,
            offices.Count(o => o.TenantId is not null),
            offices.Sum(o => o.OldVersions),
            offices.Sum(o => o.OldVersionBytes),
            offices.Sum(o => o.DeletedObjectVersions),
            offices.Sum(o => o.DeletedObjectBytes)
        );
    }

    private static DateTime? ToUtc(DateTime? value) =>
        value is null ? null : DateTime.SpecifyKind(value.Value.ToUniversalTime(), DateTimeKind.Utc);
}
