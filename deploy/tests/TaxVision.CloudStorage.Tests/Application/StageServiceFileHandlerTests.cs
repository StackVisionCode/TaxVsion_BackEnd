using BuildingBlocks.Results;
using Microsoft.Extensions.Options;
using TaxVision.CloudStorage.Application.Abstractions;
using TaxVision.CloudStorage.Application.Configuration;
using TaxVision.CloudStorage.Application.Files.Staging;
using TaxVision.CloudStorage.Domain.Files;
using TaxVision.CloudStorage.Domain.Quotas;

namespace TaxVision.CloudStorage.Tests.Application;

/// <summary>
/// Zona temporal de servicio (VEH-PB): CloudStorage solo deja los bytes en su bucket temporal y devuelve la
/// referencia. No crea archivo, no reserva cuota y solo admite las carpetas y el formato que conoce.
/// </summary>
public sealed class StageServiceFileHandlerTests
{
    private static readonly byte[] Webp = [0x52, 0x49, 0x46, 0x46, 0, 0, 0, 0, 0x57, 0x45, 0x42, 0x50];

    [Fact]
    public async Task Vehicle_photo_is_written_under_the_mobile_prefix_of_the_temp_bucket()
    {
        var (tenant, fileId) = (Guid.NewGuid(), Guid.NewGuid());
        var writer = new FakeStagingWriter();
        var limits = Limits(tenant, out var limit);

        var result = await Stage(new(tenant, fileId, "VehiclePhotos", "image/webp", Webp), writer, limits);

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Code : null);
        Assert.Equal("taxvision-temp", result.Value.Bucket);
        Assert.Equal($"mobile/vehicle-photos/{tenant:N}/{fileId:N}.webp", result.Value.ObjectKey);
        var written = Assert.Single(writer.Written);
        Assert.Equal((result.Value.Bucket, result.Value.ObjectKey, "image/webp", Webp.Length), written);
        Assert.Equal(0, limit.ReservedBytes);
    }

    [Theory]
    [InlineData("Documents")]
    [InlineData("Avatars")]
    [InlineData("Nope")]
    public async Task Only_folders_open_to_staging_are_accepted(string folder)
    {
        var writer = new FakeStagingWriter();
        var tenant = Guid.NewGuid();

        var result = await Stage(
            new(tenant, Guid.NewGuid(), folder, "image/webp", Webp),
            writer,
            Limits(tenant, out _)
        );

        Assert.Equal(ServiceFileStaging.NotAllowed, result.Error);
        Assert.Empty(writer.Written);
    }

    [Theory]
    [InlineData("image/jpeg")]
    [InlineData("application/pdf")]
    public async Task Only_the_normalized_format_is_accepted(string contentType)
    {
        var writer = new FakeStagingWriter();
        var tenant = Guid.NewGuid();

        var result = await Stage(
            new(tenant, Guid.NewGuid(), "VehiclePhotos", contentType, Webp),
            writer,
            Limits(tenant, out _)
        );

        Assert.Equal(FileErrors.UnsupportedType, result.Error);
        Assert.Empty(writer.Written);
    }

    [Fact]
    public async Task Over_the_folder_limit_is_rejected_and_empty_is_invalid()
    {
        var writer = new FakeStagingWriter();
        var tenant = Guid.NewGuid();
        var limits = Limits(tenant, out _);
        var tooBig = new byte[TestFilePolicyCatalog.Folder(FolderType.VehiclePhotos).MaxSizeBytes + 1];

        var large = await Stage(new(tenant, Guid.NewGuid(), "VehiclePhotos", "image/webp", tooBig), writer, limits);
        var empty = await Stage(new(tenant, Guid.NewGuid(), "VehiclePhotos", "image/webp", []), writer, limits);

        Assert.Equal(FileErrors.FileTooLarge, large.Error);
        Assert.Equal(FileErrors.InvalidSize, empty.Error);
        Assert.Empty(writer.Written);
    }

    [Fact]
    public async Task Storage_failure_is_a_transient_error()
    {
        var tenant = Guid.NewGuid();

        var result = await Stage(
            new(tenant, Guid.NewGuid(), "VehiclePhotos", "image/webp", Webp),
            new FakeStagingWriter { Fails = true },
            Limits(tenant, out _)
        );

        Assert.Equal(ServiceFileStaging.Unavailable, result.Error);
    }

    private static Task<Result<StagedFileResponse>> Stage(
        StageServiceFileCommand command,
        FakeStagingWriter writer,
        FakeStorageLimitRepository limits
    ) =>
        StageServiceFileHandler.Handle(
            command,
            limits,
            new FakeUploadPolicyResolver(),
            writer,
            Options.Create(new CloudStorageOptions()),
            CancellationToken.None
        );

    private static FakeStorageLimitRepository Limits(Guid tenant, out TenantStorageLimit limit)
    {
        var limits = new FakeStorageLimitRepository();
        limit = TenantStorageLimit.Create(tenant, "starter", 100_000_000, 100_000_000);
        limits.Seed(limit);
        return limits;
    }

    private sealed class FakeStagingWriter : IStagingObjectWriter
    {
        public bool Fails { get; init; }
        public List<(string Bucket, string Key, string ContentType, int Length)> Written { get; } = [];

        public Task WriteAsync(
            string bucket,
            string objectKey,
            byte[] content,
            string contentType,
            CancellationToken ct
        )
        {
            if (Fails)
                throw new IOException("MinIO down");
            Written.Add((bucket, objectKey, contentType, content.Length));
            return Task.CompletedTask;
        }
    }
}
