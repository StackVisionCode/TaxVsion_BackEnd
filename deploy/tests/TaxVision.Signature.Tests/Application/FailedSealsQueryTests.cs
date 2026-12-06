using TaxVision.Signature.Application.Platform;

namespace TaxVision.Signature.Tests.Application;

/// <summary>Sellados fallidos de plataforma: solo metadatos, nunca datos del firmante ni títulos.</summary>
public sealed class FailedSealsQueryTests
{
    private static readonly string[] ForbiddenFragments =
    [
        "Signer",
        "Email",
        "Name",
        "Phone",
        "Title",
        "Ip",
        "UserAgent",
        "Address",
        "Token",
        "File",
    ];

    [Theory]
    [InlineData(typeof(FailedSealsResponse))]
    [InlineData(typeof(FailedSealItem))]
    [InlineData(typeof(FailedSealTenantCount))]
    public void Has_no_signer_data(Type dto)
    {
        var leaks = dto.GetProperties()
            .Select(property => property.Name)
            .Where(name => ForbiddenFragments.Any(fragment => name.Contains(fragment, StringComparison.Ordinal)))
            .ToList();

        Assert.Empty(leaks);
    }

    [Fact]
    public async Task Clamps_the_page_size_and_passes_the_tenant_filter()
    {
        var reader = new RecordingReader();
        var tenantId = Guid.NewGuid();

        await ListFailedSealsHandler.Handle(new ListFailedSealsQuery(tenantId, 10_000), reader, CancellationToken.None);

        Assert.Equal(tenantId, reader.TenantId);
        Assert.Equal(ListFailedSealsQuery.MaxTake, reader.Take);
    }

    private sealed class RecordingReader : IFailedSealsReader
    {
        public Guid? TenantId { get; private set; }
        public int Take { get; private set; }

        public Task<FailedSealsResponse> ListAsync(Guid? tenantId, int take, CancellationToken ct)
        {
            TenantId = tenantId;
            Take = take;
            return Task.FromResult(new FailedSealsResponse(0, [], []));
        }
    }
}
