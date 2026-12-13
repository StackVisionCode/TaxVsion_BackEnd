using System.Net;
using Amazon.S3;
using Amazon.S3.Model;
using BuildingBlocks.Platform.Ops;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TaxVision.CloudStorage.Application.Configuration;

namespace TaxVision.CloudStorage.Infrastructure.Storage;

/// <summary>
/// D-84 (SP-15): busca los objetos guardados sin cifrar y, fuera de simulación, los copia sobre sí mismos con SSE-S3
/// (mismos metadatos y etiquetas). En el bucket con versiones la copia pasa a ser la versión actual y la vieja, sin
/// cifrar, la vence la regla de versiones viejas (D-71). Va por lotes con tope de velocidad; si se corta, la siguiente
/// vuelta salta lo que ya quedó cifrado y sigue con el resto.
/// </summary>
public sealed class ObjectEncryptionBackfillService(
    IAmazonS3 s3,
    IOptions<CloudStorageOptions> storageOptions,
    IOptions<MinioOptions> minioOptions,
    IOptions<ObjectEncryptionBackfillOptions> options,
    ILogger<ObjectEncryptionBackfillService> logger,
    IJobRunRecorder? recorder = null,
    TimeProvider? clock = null
) : BackgroundService
{
    public const string JobName = "cloudstorage-object-encryption-backfill";

    // Tope de CopyObject en una sola llamada; lo más grande se cuenta como saltado.
    public const long MaxSingleCopyBytes = 5L * 1024 * 1024 * 1024;

    // Seguidas sin poder copiar (por ejemplo, MinIO sin KMS): se corta la vuelta.
    private const int MaxConsecutiveFailures = 5;
    private static readonly TimeSpan FirstRunDelay = TimeSpan.FromMinutes(15);
    private static readonly TimeSpan Interval = TimeSpan.FromDays(7);

    private TimeProvider Clock => clock ?? TimeProvider.System;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Value.Enabled)
            return;
        try
        {
            await Task.Delay(FirstRunDelay, Clock, stoppingToken);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        await RunSafeAsync(stoppingToken);
        using var timer = new PeriodicTimer(Interval, Clock);
        while (await timer.WaitForNextTickAsync(stoppingToken))
            await RunSafeAsync(stoppingToken);
    }

    private async Task RunSafeAsync(CancellationToken ct)
    {
        try
        {
            // Una vuelta cortada por fallos seguidos queda como incompleta en el registro de jobs.
            await (recorder ?? NullJobRunRecorder.Instance).RunRecordedPassAsync(
                JobName,
                Clock,
                async token => !(await RunOnceAsync(token)).Any(r => r.Aborted),
                ct
            );
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception exception)
        {
            logger.LogError(exception, "Encryption backfill failed.");
        }
    }

    public async Task<IReadOnlyList<BucketEncryptionBackfill>> RunOnceAsync(CancellationToken ct)
    {
        var settings = options.Value;
        var copy = !settings.DryRun && minioOptions.Value.EncryptAtRest;
        if (!settings.DryRun && !copy)
            logger.LogWarning(
                "Encryption backfill: DryRun is off but Minio:EncryptAtRest is off too, so it only counts."
            );

        var storage = storageOptions.Value;
        // El temporal no entra: sus objetos vencen a las 24 h y los nuevos ya llegan cifrados.
        string[] buckets = [storage.MainBucket, storage.QuarantineBucket, storage.HeldBucket];
        var results = new List<BucketEncryptionBackfill>();
        foreach (var bucket in buckets)
        {
            var result = await BackfillBucketAsync(bucket, copy, settings, ct);
            results.Add(result);
            Report(result, copy);
            if (result.Aborted)
                break;
        }
        return results;
    }

    private async Task<BucketEncryptionBackfill> BackfillBucketAsync(
        string bucket,
        bool copy,
        ObjectEncryptionBackfillOptions settings,
        CancellationToken ct
    )
    {
        var result = new BucketEncryptionBackfill(bucket);
        var batchSize = Math.Clamp(settings.BatchSize, 1, 1000);
        var consecutiveFailures = 0;
        string? startAfter = null;
        while (true)
        {
            var page = await s3.ListObjectsV2Async(
                new ListObjectsV2Request
                {
                    BucketName = bucket,
                    MaxKeys = batchSize,
                    StartAfter = startAfter,
                },
                ct
            );
            var objects = page.S3Objects ?? [];
            foreach (var item in objects)
            {
                if (item.Key.EndsWith('/'))
                    continue;
                var head = await TryHeadAsync(bucket, item.Key, ct);
                if (head is null)
                    continue;

                result.Scanned++;
                if (IsEncrypted(head))
                {
                    result.AlreadyEncrypted++;
                    continue;
                }
                result.Unencrypted++;
                result.UnencryptedBytes += head.ContentLength;
                if (!copy)
                    continue;
                if (head.ContentLength > MaxSingleCopyBytes)
                {
                    result.Skipped++;
                    continue;
                }

                switch (await TryRewriteAsync(bucket, item.Key, head.ETag, ct))
                {
                    case RewriteOutcome.Rewritten:
                        result.Rewritten++;
                        consecutiveFailures = 0;
                        break;
                    case RewriteOutcome.Changed:
                        result.Skipped++;
                        break;
                    default:
                        result.Failed++;
                        if (++consecutiveFailures >= MaxConsecutiveFailures)
                        {
                            result.Aborted = true;
                            logger.LogError(
                                "Encryption backfill stopped in {Bucket} after {Failures} failed copies in a row. Check that MinIO has MINIO_KMS_SECRET_KEY.",
                                bucket,
                                consecutiveFailures
                            );
                            return result;
                        }
                        break;
                }
                if (settings.MaxCopiesPerSecond > 0)
                    await Task.Delay(TimeSpan.FromSeconds(1.0 / settings.MaxCopiesPerSecond), Clock, ct);
            }

            if (objects.Count == 0 || page.IsTruncated != true)
                return result;
            startAfter = objects[^1].Key;
            logger.LogInformation(
                "Encryption backfill {Bucket}: {Scanned} objects checked so far.",
                bucket,
                result.Scanned
            );
            if (settings.BatchPauseMilliseconds > 0)
                await Task.Delay(TimeSpan.FromMilliseconds(settings.BatchPauseMilliseconds), Clock, ct);
        }
    }

    private async Task<GetObjectMetadataResponse?> TryHeadAsync(string bucket, string key, CancellationToken ct)
    {
        try
        {
            return await s3.GetObjectMetadataAsync(new GetObjectMetadataRequest { BucketName = bucket, Key = key }, ct);
        }
        catch (AmazonS3Exception exception) when (exception.StatusCode == HttpStatusCode.NotFound)
        {
            // Se borró entre el listado y la lectura.
            return null;
        }
    }

    private async Task<RewriteOutcome> TryRewriteAsync(string bucket, string key, string etag, CancellationToken ct)
    {
        try
        {
            await s3.CopyObjectAsync(
                new CopyObjectRequest
                {
                    SourceBucket = bucket,
                    SourceKey = key,
                    DestinationBucket = bucket,
                    DestinationKey = key,
                    // COPY conserva metadatos y etiquetas; el if-match evita pisar una versión subida en medio.
                    MetadataDirective = S3MetadataDirective.COPY,
                    TaggingDirective = TaggingDirective.COPY,
                    ServerSideEncryptionMethod = ServerSideEncryptionMethod.AES256,
                    ETagToMatch = etag,
                },
                ct
            );
            return RewriteOutcome.Rewritten;
        }
        catch (AmazonS3Exception exception)
            when (exception.StatusCode is HttpStatusCode.PreconditionFailed or HttpStatusCode.NotFound)
        {
            return RewriteOutcome.Changed;
        }
        catch (AmazonS3Exception exception)
        {
            logger.LogWarning(
                "Encryption backfill could not rewrite an object in {Bucket}: {ErrorCode} {Message}",
                bucket,
                exception.ErrorCode,
                exception.Message
            );
            return RewriteOutcome.Failed;
        }
    }

    private static bool IsEncrypted(GetObjectMetadataResponse head) =>
        !string.IsNullOrEmpty(head.ServerSideEncryptionMethod?.Value)
        || !string.IsNullOrEmpty(head.ServerSideEncryptionCustomerMethod?.Value);

    private void Report(BucketEncryptionBackfill result, bool copy)
    {
        if (!copy)
        {
            logger.LogInformation(
                "Encryption backfill (simulation) {Bucket}: {Unencrypted} of {Scanned} objects are not encrypted ({Bytes} bytes). Nothing was copied.",
                result.Bucket,
                result.Unencrypted,
                result.Scanned,
                result.UnencryptedBytes
            );
            return;
        }
        logger.LogInformation(
            "Encryption backfill {Bucket}: {Rewritten} rewritten encrypted, {Skipped} skipped, {Failed} failed, {AlreadyEncrypted} already encrypted, out of {Scanned}.",
            result.Bucket,
            result.Rewritten,
            result.Skipped,
            result.Failed,
            result.AlreadyEncrypted,
            result.Scanned
        );
    }

    private enum RewriteOutcome
    {
        Rewritten,
        Changed,
        Failed,
    }
}

/// <summary>Conteo de una vuelta del job por bucket.</summary>
public sealed class BucketEncryptionBackfill(string bucket)
{
    public string Bucket { get; } = bucket;
    public int Scanned { get; internal set; }
    public int AlreadyEncrypted { get; internal set; }
    public int Unencrypted { get; internal set; }
    public long UnencryptedBytes { get; internal set; }
    public int Rewritten { get; internal set; }
    public int Skipped { get; internal set; }
    public int Failed { get; internal set; }
    public bool Aborted { get; internal set; }
}
