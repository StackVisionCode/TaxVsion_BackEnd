using BuildingBlocks.Common;
using TaxVision.Auth.Application.Abstractions;
using TaxVision.Auth.Application.Operators.Queries;

namespace TaxVision.Auth.Tests.Application;

/// <summary>V2-F1-L12 (DV2-14): directorio de operadores con tope de página y sin IP.</summary>
public sealed class ListPlatformOperatorsQueryTests
{
    private readonly RecordingDirectory _directory = new();

    [Theory]
    [InlineData(0, 500, 1, 100)]
    [InlineData(-3, 0, 1, 1)]
    [InlineData(2, 50, 2, 50)]
    public async Task Page_size_is_capped_at_100(int page, int size, int expectedPage, int expectedSize)
    {
        await ListPlatformOperatorsHandler.Handle(new ListPlatformOperatorsQuery(page, size), _directory, default);

        Assert.Equal((expectedPage, expectedSize), _directory.Requested);
    }

    [Fact]
    public void Never_returns_ip()
    {
        var properties = typeof(PlatformOperatorResponse).GetProperties().Select(property => property.Name);

        Assert.DoesNotContain(properties, name => name.Contains("Ip", StringComparison.Ordinal));
        Assert.Equal(typeof(DateOnly?), typeof(PlatformOperatorResponse).GetProperty("LastAccessDate")!.PropertyType);
    }

    // V2-F4-L05: la consola lee del directorio el Owner, la cuenta de emergencia, el último acceso completo, el alta
    // y el estado del aviso §7216. Solo se agregan campos.
    [Theory]
    [InlineData("IsOwner", typeof(bool))]
    [InlineData("IsBreakGlass", typeof(bool))]
    [InlineData("BreakGlassExpiresAtUtc", typeof(DateTime?))]
    [InlineData("BreakGlassReviewedAtUtc", typeof(DateTime?))]
    [InlineData("LastAccessAtUtc", typeof(DateTime?))]
    [InlineData("CreatedAtUtc", typeof(DateTime))]
    [InlineData("AttestationStatus", typeof(string))]
    [InlineData("LastAccessDate", typeof(DateOnly?))]
    public void Exposes_the_console_directory_fields(string name, Type type) =>
        Assert.Equal(type, typeof(PlatformOperatorResponse).GetProperty(name)?.PropertyType);

    [Fact]
    public async Task Unknown_operator_is_not_found()
    {
        var result = await GetPlatformOperatorHandler.Handle(
            new GetPlatformOperatorQuery(Guid.NewGuid()),
            _directory,
            default
        );

        Assert.Equal("User.NotFound", result.Error.Code);
    }

    private sealed class RecordingDirectory : IPlatformOperatorDirectory
    {
        public (int Page, int Size) Requested { get; private set; }

        public Task<PagedResult<PlatformOperatorResponse>> ListAsync(
            int page,
            int size,
            string? search,
            bool? isActive,
            CancellationToken ct
        )
        {
            Requested = (page, size);
            return Task.FromResult(new PagedResult<PlatformOperatorResponse>([], page, size, 0));
        }

        public Task<PlatformOperatorResponse?> GetAsync(Guid userId, CancellationToken ct) =>
            Task.FromResult<PlatformOperatorResponse?>(null);
    }
}
