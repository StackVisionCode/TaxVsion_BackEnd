using System.Runtime.CompilerServices;
using Amazon.S3;
using Amazon.S3.Model;

namespace TaxVision.CloudStorage.Infrastructure.Storage;

/// <summary>
/// Listado de versiones con el SDK de AWS: el de MinIO se corta en las primeras 1000 y no dice cuál es la actual.
/// </summary>
internal static class S3ObjectVersions
{
    /// <summary>Todas las versiones bajo el prefijo, página por página, incluidos los marcadores de borrado.</summary>
    public static async IAsyncEnumerable<S3ObjectVersion> ListAllVersionsAsync(
        this IAmazonS3 s3,
        string bucket,
        string? prefix,
        [EnumeratorCancellation] CancellationToken ct
    )
    {
        var request = new ListVersionsRequest { BucketName = bucket, Prefix = prefix };
        while (true)
        {
            var page = await s3.ListVersionsAsync(request, ct);
            foreach (var version in page.Versions ?? [])
                yield return version;
            if (page.IsTruncated != true)
                yield break;
            request.KeyMarker = page.NextKeyMarker;
            request.VersionIdMarker = page.NextVersionIdMarker;
        }
    }
}
