using System.Net;
using System.Reflection;
using Amazon.S3;
using Amazon.S3.Model;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using TaxVision.CloudStorage.Application.Configuration;
using TaxVision.CloudStorage.Infrastructure.Storage;

namespace TaxVision.CloudStorage.Tests.Storage;

/// <summary>
/// D-84 (SP-15): el job busca los objetos guardados sin cifrar. En simulación solo cuenta por bucket; en real los copia
/// sobre sí mismos con SSE-S3 conservando metadatos, por lotes y saltando lo que cambió en medio.
/// </summary>
public sealed class ObjectEncryptionBackfillServiceTests
{
    private const string Main = "taxvision-storage";
    private const string Quarantine = "taxvision-quarantine";
    private const string Held = "taxvision-held";
    private const string Temp = "taxvision-temp";

    [Fact]
    public async Task Simulation_counts_unencrypted_objects_per_bucket_and_copies_nothing()
    {
        var s3 = FakeS3.Create();
        s3.Put(Main, "tenants/a", size: 10);
        s3.Put(Main, "tenants/b", size: 20, encrypted: true);
        s3.Put(Main, "tenants/c", size: 30);
        s3.Put(Quarantine, "q", size: 5);
        s3.Put(Temp, "t", size: 7);
        var logger = new ListLogger<ObjectEncryptionBackfillService>();

        var results = await Service(s3, dryRun: true, logger: logger).RunOnceAsync(CancellationToken.None);

        var main = results.Single(r => r.Bucket == Main);
        Assert.Equal((3, 1, 2, 40L), (main.Scanned, main.AlreadyEncrypted, main.Unencrypted, main.UnencryptedBytes));
        Assert.Equal(1, results.Single(r => r.Bucket == Quarantine).Unencrypted);
        Assert.Equal(0, results.Single(r => r.Bucket == Held).Scanned);
        Assert.Empty(s3.Copies);
        // El temporal no entra: sus objetos vencen a las 24 h.
        Assert.DoesNotContain(s3.Lists, l => l.BucketName == Temp);
        Assert.Contains(
            logger.Entries,
            e => e.Message.Contains("simulation", StringComparison.OrdinalIgnoreCase) && e.Message.Contains(Main)
        );
    }

    [Fact]
    public async Task Real_mode_rewrites_unencrypted_objects_onto_themselves_with_SSE_S3()
    {
        var s3 = FakeS3.Create();
        s3.Put(Main, "tenants/a", size: 10);
        s3.Put(Main, "tenants/b", size: 20, encrypted: true);
        s3.Put(Main, "tenants/c", size: 30);

        var results = await Service(s3, dryRun: false).RunOnceAsync(CancellationToken.None);

        Assert.Equal(["tenants/a", "tenants/c"], s3.Copies.Select(c => c.SourceKey).ToArray());
        Assert.All(
            s3.Copies,
            copy =>
            {
                Assert.Equal(Main, copy.SourceBucket);
                Assert.Equal(Main, copy.DestinationBucket);
                Assert.Equal(copy.SourceKey, copy.DestinationKey);
                Assert.Equal(ServerSideEncryptionMethod.AES256, copy.ServerSideEncryptionMethod);
                Assert.Equal(S3MetadataDirective.COPY, copy.MetadataDirective);
                Assert.Equal(s3.OriginalETag(Main, copy.SourceKey), copy.ETagToMatch);
                Assert.Null(copy.SourceVersionId);
            }
        );
        Assert.Equal(2, results.Single(r => r.Bucket == Main).Rewritten);
        Assert.True(s3.IsEncrypted(Main, "tenants/a"));
    }

    [Fact]
    public async Task Real_mode_needs_encryption_at_rest_switched_on()
    {
        var s3 = FakeS3.Create();
        s3.Put(Main, "tenants/a", size: 10);

        var results = await Service(s3, dryRun: false, encryptAtRest: false).RunOnceAsync(CancellationToken.None);

        Assert.Empty(s3.Copies);
        Assert.Equal(1, results.Single(r => r.Bucket == Main).Unencrypted);
    }

    [Fact]
    public async Task It_walks_each_bucket_in_batches_from_where_the_last_page_ended()
    {
        var s3 = FakeS3.Create();
        foreach (var key in new[] { "k1", "k2", "k3", "k4", "k5" })
            s3.Put(Main, key, size: 1);

        var results = await Service(s3, dryRun: false, batchSize: 2).RunOnceAsync(CancellationToken.None);

        var pages = s3.Lists.Where(l => l.BucketName == Main).ToList();
        Assert.All(pages, p => Assert.Equal(2, p.MaxKeys));
        Assert.Equal(["", "k2", "k4"], pages.Select(p => p.StartAfter ?? "").ToArray());
        Assert.Equal(5, results.Single(r => r.Bucket == Main).Rewritten);
    }

    [Fact]
    public async Task A_second_run_finds_nothing_left_to_rewrite()
    {
        var s3 = FakeS3.Create();
        s3.Put(Main, "tenants/a", size: 10);
        var service = Service(s3, dryRun: false);

        await service.RunOnceAsync(CancellationToken.None);
        var second = await service.RunOnceAsync(CancellationToken.None);

        Assert.Single(s3.Copies);
        Assert.Equal(1, second.Single(r => r.Bucket == Main).AlreadyEncrypted);
    }

    [Fact]
    public async Task An_object_replaced_between_reading_and_copying_is_skipped()
    {
        var s3 = FakeS3.Create();
        s3.Put(Main, "tenants/a", size: 10);
        s3.Put(Main, "tenants/c", size: 30);
        s3.CopyFailure = copy =>
            copy.SourceKey == "tenants/a"
                ? new AmazonS3Exception("At least one of the pre-conditions you specified did not hold")
                {
                    StatusCode = HttpStatusCode.PreconditionFailed,
                }
                : null;

        var results = await Service(s3, dryRun: false).RunOnceAsync(CancellationToken.None);

        var main = results.Single(r => r.Bucket == Main);
        Assert.Equal((1, 1, 0), (main.Rewritten, main.Skipped, main.Failed));
    }

    [Fact]
    public async Task Without_KMS_the_copies_fail_and_the_run_stops()
    {
        var s3 = FakeS3.Create();
        for (var i = 0; i < 7; i++)
            s3.Put(Main, $"tenants/{i}", size: 1);
        s3.Put(Quarantine, "q", size: 1);
        s3.CopyFailure = _ => new AmazonS3Exception("KMS is not configured")
        {
            StatusCode = HttpStatusCode.NotImplemented,
        };
        var logger = new ListLogger<ObjectEncryptionBackfillService>();

        var results = await Service(s3, dryRun: false, logger: logger).RunOnceAsync(CancellationToken.None);

        var main = results.Single(r => r.Bucket == Main);
        Assert.True(main.Aborted);
        Assert.Equal(5, main.Failed);
        Assert.DoesNotContain(s3.Lists, l => l.BucketName == Quarantine);
        Assert.Contains(logger.Entries, e => e.Level == LogLevel.Error);
    }

    private static ObjectEncryptionBackfillService Service(
        FakeS3 s3,
        bool dryRun,
        bool encryptAtRest = true,
        int batchSize = 200,
        ILogger<ObjectEncryptionBackfillService>? logger = null
    ) =>
        new(
            s3.Client,
            Options.Create(new CloudStorageOptions()),
            Options.Create(new MinioOptions { EncryptAtRest = encryptAtRest }),
            Options.Create(
                new ObjectEncryptionBackfillOptions
                {
                    DryRun = dryRun,
                    BatchSize = batchSize,
                    MaxCopiesPerSecond = 0,
                    BatchPauseMilliseconds = 0,
                }
            ),
            logger ?? NullLogger<ObjectEncryptionBackfillService>.Instance
        );

    /// <summary>S3 en memoria: listado por páginas (StartAfter + MaxKeys), lectura de cabeceras y copia.</summary>
    public class FakeS3 : DispatchProxy
    {
        private readonly Dictionary<string, SortedDictionary<string, StoredObject>> _buckets = new(
            StringComparer.Ordinal
        );
        private readonly Dictionary<(string, string), string> _originalETags = [];

        public IAmazonS3 Client { get; private set; } = null!;
        public List<ListObjectsV2Request> Lists { get; } = [];
        public List<CopyObjectRequest> Copies { get; } = [];
        public Func<CopyObjectRequest, Exception?>? CopyFailure { get; set; }

        public static FakeS3 Create()
        {
            var client = Create<IAmazonS3, FakeS3>();
            var fake = (FakeS3)(object)client;
            fake.Client = client;
            return fake;
        }

        public void Put(string bucket, string key, long size, bool encrypted = false)
        {
            if (!_buckets.TryGetValue(bucket, out var objects))
                _buckets[bucket] = objects = new SortedDictionary<string, StoredObject>(StringComparer.Ordinal);
            var etag = $"\"{Guid.NewGuid():N}\"";
            objects[key] = new StoredObject(size, encrypted, etag);
            _originalETags[(bucket, key)] = etag;
        }

        public string OriginalETag(string bucket, string key) => _originalETags[(bucket, key)];

        public bool IsEncrypted(string bucket, string key) => _buckets[bucket][key].Encrypted;

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            var name = targetMethod!.Name;
            return (name, args?[0]) switch
            {
                (nameof(IAmazonS3.ListObjectsV2Async), ListObjectsV2Request list) => List(list),
                (nameof(IAmazonS3.GetObjectMetadataAsync), GetObjectMetadataRequest head) => Head(head),
                (nameof(IAmazonS3.CopyObjectAsync), CopyObjectRequest copy) => Copy(copy),
                _ => throw new NotSupportedException(name),
            };
        }

        private Task<ListObjectsV2Response> List(ListObjectsV2Request request)
        {
            Lists.Add(request);
            var keys = _buckets.TryGetValue(request.BucketName, out var objects)
                ? objects.Keys.Where(k =>
                    request.StartAfter is null || string.CompareOrdinal(k, request.StartAfter) > 0
                )
                : [];
            var all = keys.ToList();
            var page = all.Take(request.MaxKeys ?? 1000).ToList();
            return Task.FromResult(
                new ListObjectsV2Response
                {
                    S3Objects = page.Select(k => new S3Object { Key = k, Size = objects![k].Size }).ToList(),
                    IsTruncated = all.Count > page.Count,
                }
            );
        }

        private Task<GetObjectMetadataResponse> Head(GetObjectMetadataRequest request)
        {
            if (
                !_buckets.TryGetValue(request.BucketName, out var objects)
                || !objects.TryGetValue(request.Key, out var stored)
            )
                return Task.FromException<GetObjectMetadataResponse>(
                    new AmazonS3Exception("Not Found") { StatusCode = HttpStatusCode.NotFound }
                );
            return Task.FromResult(
                new GetObjectMetadataResponse
                {
                    ETag = stored.ETag,
                    ContentLength = stored.Size,
                    ServerSideEncryptionMethod = stored.Encrypted ? ServerSideEncryptionMethod.AES256 : null,
                }
            );
        }

        private Task<CopyObjectResponse> Copy(CopyObjectRequest request)
        {
            Copies.Add(request);
            if (CopyFailure?.Invoke(request) is { } failure)
                return Task.FromException<CopyObjectResponse>(failure);
            var objects = _buckets[request.DestinationBucket];
            var source = _buckets[request.SourceBucket][request.SourceKey];
            objects[request.DestinationKey] = source with
            {
                Encrypted = request.ServerSideEncryptionMethod == ServerSideEncryptionMethod.AES256,
                ETag = $"\"{Guid.NewGuid():N}\"",
            };
            return Task.FromResult(new CopyObjectResponse());
        }

        private sealed record StoredObject(long Size, bool Encrypted, string ETag);
    }
}
