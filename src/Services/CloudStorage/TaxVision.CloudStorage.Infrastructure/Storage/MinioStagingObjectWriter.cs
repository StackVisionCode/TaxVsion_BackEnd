using Minio;
using Minio.DataModel.Args;
using TaxVision.CloudStorage.Application.Abstractions;

namespace TaxVision.CloudStorage.Infrastructure.Storage;

/// <summary>PUT a la zona temporal con la cuenta interna de CloudStorage (la misma de <see cref="MinioObjectStorage"/>).</summary>
public sealed class MinioStagingObjectWriter(IMinioClient client) : IStagingObjectWriter
{
    public async Task WriteAsync(
        string bucket,
        string objectKey,
        byte[] content,
        string contentType,
        CancellationToken ct
    )
    {
        using var stream = new MemoryStream(content, writable: false);
        await client.PutObjectAsync(
            new PutObjectArgs()
                .WithBucket(bucket)
                .WithObject(objectKey)
                .WithStreamData(stream)
                .WithObjectSize(content.LongLength)
                .WithContentType(contentType),
            ct
        );
    }
}
