using Amazon.S3;
using Amazon.S3.Model;
using Minio;
using TaxVision.CloudStorage.Infrastructure.Storage;

namespace TaxVision.CloudStorage.Tests.Integration;

/// <summary>
/// Contra una MinIO real: el listado de versiones sigue después de las primeras 1000. Usa un bucket propio con
/// versionado y lo borra al final.
/// </summary>
public sealed class ObjectVersionListingIntegrationTests
{
    private const int Versions = 1_010;

    [MinioFact]
    public async Task More_than_a_thousand_versions_are_all_deleted()
    {
        using var minio = new MinioClient()
            .WithEndpoint(MinioFactAttribute.Endpoint)
            .WithCredentials(MinioFactAttribute.AccessKey, MinioFactAttribute.SecretKey)
            .Build();
        using var s3 = new AmazonS3Client(
            MinioFactAttribute.AccessKey,
            MinioFactAttribute.SecretKey,
            new AmazonS3Config
            {
                ServiceURL = $"http://{MinioFactAttribute.Endpoint}",
                ForcePathStyle = true,
                UseHttp = true,
            }
        );
        var bucket = $"versions-{Guid.NewGuid():N}";
        await s3.PutBucketAsync(bucket);
        try
        {
            await s3.PutBucketVersioningAsync(
                new PutBucketVersioningRequest
                {
                    BucketName = bucket,
                    VersioningConfig = new S3BucketVersioningConfig { Status = VersionStatus.Enabled },
                }
            );
            await Parallel.ForEachAsync(
                Enumerable.Range(0, Versions),
                new ParallelOptions { MaxDegreeOfParallelism = 8 },
                async (i, ct) =>
                    await s3.PutObjectAsync(
                        new PutObjectRequest
                        {
                            BucketName = bucket,
                            Key = $"tenants/a/file-{i % 20:D2}.txt",
                            ContentBody = "x",
                        },
                        ct
                    )
            );
            await s3.PutObjectAsync(
                new PutObjectRequest
                {
                    BucketName = bucket,
                    Key = "tenants/ab/other.txt",
                    ContentBody = "x",
                }
            );
            // Borrado normal: deja el marcador y las versiones.
            await s3.DeleteObjectAsync(bucket, "tenants/a/file-00.txt");

            var deleted = await new MinioObjectStorage(minio, minio, s3).DeleteUnderPrefixAsync(
                bucket,
                "tenants/a/",
                new HashSet<string>(),
                CancellationToken.None
            );

            Assert.Equal(20, deleted);
            var left = await s3.ListVersionsAsync(bucket);
            Assert.Equal("tenants/ab/other.txt", Assert.Single(left.Versions).Key);
        }
        finally
        {
            while (true)
            {
                var page = await s3.ListVersionsAsync(bucket);
                foreach (var item in page.Versions ?? [])
                    await s3.DeleteObjectAsync(bucket, item.Key, item.VersionId);
                if (page.IsTruncated != true)
                    break;
            }
            await s3.DeleteBucketAsync(bucket);
        }
    }
}

/// <summary>Corre solo si hay una MinIO indicada en <c>TEST_MINIO_ENDPOINT/ACCESS_KEY/SECRET_KEY</c>.</summary>
public sealed class MinioFactAttribute : FactAttribute
{
    public static string? Endpoint => Environment.GetEnvironmentVariable("TEST_MINIO_ENDPOINT");
    public static string? AccessKey => Environment.GetEnvironmentVariable("TEST_MINIO_ACCESS_KEY");
    public static string? SecretKey => Environment.GetEnvironmentVariable("TEST_MINIO_SECRET_KEY");

    public MinioFactAttribute()
    {
        Timeout = 180_000;
        if (string.IsNullOrEmpty(Endpoint) || string.IsNullOrEmpty(AccessKey) || string.IsNullOrEmpty(SecretKey))
            Skip = "Necesita TEST_MINIO_ENDPOINT, TEST_MINIO_ACCESS_KEY y TEST_MINIO_SECRET_KEY.";
    }
}
