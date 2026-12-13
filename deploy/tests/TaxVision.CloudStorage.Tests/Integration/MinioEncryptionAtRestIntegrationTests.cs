using Amazon.S3;
using Amazon.S3.Model;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Minio;
using Minio.DataModel.Args;
using TaxVision.CloudStorage.Application.Configuration;
using TaxVision.CloudStorage.Infrastructure.Storage;

namespace TaxVision.CloudStorage.Tests.Integration;

/// <summary>
/// D-84 (SP-15): contra una MinIO con KMS, el cifrado por defecto del bucket cifra lo nuevo y el job reescribe cifrado
/// lo viejo con sus metadatos. Usa un bucket propio que borra al final.
/// </summary>
public sealed class MinioEncryptionAtRestIntegrationTests
{
    private const string NeedsKms =
        "Necesita una MinIO con KMS (MINIO_KMS_SECRET_KEY) en D84_MINIO_ENDPOINT, D84_MINIO_ACCESS_KEY y "
        + "D84_MINIO_SECRET_KEY. La MinIO local no tiene KMS y no se toca (D-84).";

    [Fact(Skip = NeedsKms)]
    public async Task New_and_rewritten_objects_end_up_encrypted_with_their_metadata()
    {
        var endpoint = Environment.GetEnvironmentVariable("D84_MINIO_ENDPOINT")!;
        var accessKey = Environment.GetEnvironmentVariable("D84_MINIO_ACCESS_KEY")!;
        var secretKey = Environment.GetEnvironmentVariable("D84_MINIO_SECRET_KEY")!;
        using var minio = new MinioClient().WithEndpoint(endpoint).WithCredentials(accessKey, secretKey).Build();
        using var s3 = new AmazonS3Client(
            accessKey,
            secretKey,
            new AmazonS3Config
            {
                ServiceURL = $"http://{endpoint}",
                ForcePathStyle = true,
                UseHttp = true,
            }
        );
        var bucket = $"d84-encryption-{Guid.NewGuid():N}";
        await minio.MakeBucketAsync(new MakeBucketArgs().WithBucket(bucket));
        try
        {
            var old = new PutObjectRequest
            {
                BucketName = bucket,
                Key = "old.txt",
                ContentBody = "old",
                ContentType = "text/plain",
            };
            old.Metadata.Add("origin", "d84");
            await s3.PutObjectAsync(old);

            var failed = await MinioBucketEncryption.EnsureAsync(
                minio,
                [bucket],
                enabled: true,
                NullLogger.Instance,
                CancellationToken.None
            );
            Assert.Empty(failed);

            await s3.PutObjectAsync(
                new PutObjectRequest
                {
                    BucketName = bucket,
                    Key = "new.txt",
                    ContentBody = "new",
                }
            );
            Assert.Equal(
                ServerSideEncryptionMethod.AES256,
                (await s3.GetObjectMetadataAsync(bucket, "new.txt")).ServerSideEncryptionMethod
            );

            var job = new ObjectEncryptionBackfillService(
                s3,
                Options.Create(
                    new CloudStorageOptions
                    {
                        MainBucket = bucket,
                        QuarantineBucket = bucket,
                        HeldBucket = bucket,
                    }
                ),
                Options.Create(new MinioOptions { EncryptAtRest = true }),
                Options.Create(
                    new ObjectEncryptionBackfillOptions
                    {
                        DryRun = false,
                        MaxCopiesPerSecond = 0,
                        BatchPauseMilliseconds = 0,
                    }
                ),
                NullLogger<ObjectEncryptionBackfillService>.Instance
            );
            var results = await job.RunOnceAsync(CancellationToken.None);

            Assert.Equal(1, results[0].Rewritten);
            var head = await s3.GetObjectMetadataAsync(bucket, "old.txt");
            Assert.Equal(ServerSideEncryptionMethod.AES256, head.ServerSideEncryptionMethod);
            Assert.Equal("d84", head.Metadata["origin"]);
            Assert.Equal("text/plain", head.Headers.ContentType);
        }
        finally
        {
            foreach (
                var item in (await s3.ListObjectsV2Async(new ListObjectsV2Request { BucketName = bucket })).S3Objects
                    ?? []
            )
                await s3.DeleteObjectAsync(bucket, item.Key);
            await minio.RemoveBucketAsync(new RemoveBucketArgs().WithBucket(bucket));
        }
    }
}
