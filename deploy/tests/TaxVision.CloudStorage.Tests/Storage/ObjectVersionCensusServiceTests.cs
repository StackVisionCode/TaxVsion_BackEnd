using System.Reflection;
using Amazon.S3;
using Amazon.S3.Model;
using Microsoft.Extensions.Options;
using TaxVision.CloudStorage.Application.Configuration;
using TaxVision.CloudStorage.Infrastructure.Storage;

namespace TaxVision.CloudStorage.Tests.Storage;

/// <summary>El conteo semanal recorre todas las páginas y distingue la versión actual de las viejas.</summary>
public sealed class ObjectVersionCensusServiceTests
{
    [Fact]
    public async Task Counts_every_page_and_tells_the_current_version_from_the_old_ones()
    {
        var tenantId = Guid.NewGuid();
        var longAgo = DateTime.UtcNow.AddDays(-90);
        var file = $"tenants/{tenantId:N}/return.pdf";
        var deleted = $"tenants/{tenantId:N}/trash.pdf";
        var versions = Enumerable
            .Range(0, 1_500)
            .Select(i => Version(file, i == 0, 10, longAgo.AddMinutes(-i)))
            .Append(Marker(deleted, longAgo))
            .Append(Version(deleted, false, 7, longAgo.AddDays(-1)))
            .ToList();
        var logger = new ListLogger<ObjectVersionCensusService>();
        var s3 = DispatchProxy.Create<IAmazonS3, PagedVersions>();
        ((PagedVersions)(object)s3).Versions = versions;

        await new ObjectVersionCensusService(
            s3,
            Options.Create(new CloudStorageOptions { MainBucket = "main" }),
            logger
        ).CountOnceAsync(CancellationToken.None);

        var line = Assert.Single(logger.Entries, e => e.Message.Contains(tenantId.ToString())).Message;
        Assert.Contains("1499 old versions (14990 bytes), 1 versions of deleted files (7 bytes)", line);
    }

    private static S3ObjectVersion Version(string key, bool latest, long size, DateTime modified) =>
        new()
        {
            Key = key,
            VersionId = Guid.NewGuid().ToString("N"),
            IsLatest = latest,
            Size = size,
            LastModified = modified,
        };

    private static S3ObjectVersion Marker(string key, DateTime modified) =>
        new()
        {
            Key = key,
            VersionId = Guid.NewGuid().ToString("N"),
            IsLatest = true,
            IsDeleteMarker = true,
            LastModified = modified,
        };

    /// <summary>S3 que entrega las versiones de 1000 en 1000.</summary>
    public class PagedVersions : DispatchProxy
    {
        private const int PageSize = 1_000;

        public List<S3ObjectVersion> Versions { get; set; } = [];

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            if (
                targetMethod!.Name != nameof(IAmazonS3.ListVersionsAsync)
                || args![0] is not ListVersionsRequest request
            )
                throw new NotSupportedException(targetMethod.Name);
            var start = request.VersionIdMarker is { } marker
                ? Versions.FindIndex(v => v.VersionId == marker && v.Key == request.KeyMarker) + 1
                : 0;
            var page = Versions.Skip(start).Take(PageSize).ToList();
            return Task.FromResult(
                new ListVersionsResponse
                {
                    Versions = page,
                    IsTruncated = start + page.Count < Versions.Count,
                    NextKeyMarker = page.LastOrDefault()?.Key,
                    NextVersionIdMarker = page.LastOrDefault()?.VersionId,
                }
            );
        }
    }
}
