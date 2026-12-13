using Microsoft.Extensions.Logging;
using Minio;
using Minio.DataModel.Args;
using Minio.DataModel.Encryption;

namespace TaxVision.CloudStorage.Infrastructure.Storage;

/// <summary>
/// D-84 (SP-15): cifrado por defecto SSE-S3 en cada bucket, con la clave KMS de MinIO. Lo que se sube o se copia
/// después queda cifrado, también lo que suben los otros servicios al temporal. Idempotente: si ya está, no escribe.
/// Sin KMS (o con cualquier otro error) deja el error en el log y sigue: el arranque no se cae por esto.
/// </summary>
public static class MinioBucketEncryption
{
    public const string S3Algorithm = "AES256";

    public static bool IsS3Default(ServerSideEncryptionConfiguration? current) =>
        string.Equals(current?.Rule?.Apply?.SSEAlgorithm, S3Algorithm, StringComparison.OrdinalIgnoreCase);

    /// <summary>Buckets que quedaron sin cifrado por defecto; vacío si todo quedó bien o la opción está apagada.</summary>
    public static async Task<IReadOnlyList<string>> EnsureAsync(
        IMinioClient client,
        IReadOnlyList<string> buckets,
        bool enabled,
        ILogger logger,
        CancellationToken ct
    )
    {
        if (!enabled)
            return [];

        var failed = new List<string>();
        foreach (var bucket in buckets)
        {
            try
            {
                if (IsS3Default(await ReadAsync(client, bucket, ct)))
                    continue;
                await client.SetBucketEncryptionAsync(
                    new SetBucketEncryptionArgs()
                        .WithBucket(bucket)
                        .WithEncryptionConfig(ServerSideEncryptionConfiguration.GetSSEConfigurationWithS3Rule()),
                    ct
                );
                logger.LogInformation("Default encryption (SSE-S3) turned on for bucket {Bucket}.", bucket);
            }
            catch (Exception exception) when (!ct.IsCancellationRequested)
            {
                failed.Add(bucket);
                logger.LogError(
                    exception,
                    "Encryption at rest is on, but bucket {Bucket} has no default encryption (SSE-S3). Check that MinIO has MINIO_KMS_SECRET_KEY. New files in this bucket stay unencrypted.",
                    bucket
                );
            }
        }
        return failed;
    }

    // Sin configuración MinIO responde con error: se trata como vacío y se escribe (escribir es idempotente).
    private static async Task<ServerSideEncryptionConfiguration?> ReadAsync(
        IMinioClient client,
        string bucket,
        CancellationToken ct
    )
    {
        try
        {
            return await client.GetBucketEncryptionAsync(new GetBucketEncryptionArgs().WithBucket(bucket), ct);
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            return null;
        }
    }
}
