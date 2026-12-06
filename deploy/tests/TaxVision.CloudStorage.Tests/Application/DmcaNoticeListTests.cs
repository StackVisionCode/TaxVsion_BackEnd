using TaxVision.CloudStorage.Application.Legal;
using TaxVision.CloudStorage.Domain.Legal;

namespace TaxVision.CloudStorage.Tests.Application;

/// <summary>Avisos DMCA de una oficina para la consola: solo metadatos, paginado y filtrable por estado.</summary>
public sealed class DmcaNoticeListTests
{
    [Fact]
    public void List_item_has_no_file_name_or_claimant()
    {
        var names = typeof(DmcaNoticeListItem).GetProperties().Select(p => p.Name).ToList();

        foreach (var forbidden in new[] { "Name", "Claimant", "Email", "Text", "Notes", "Key", "Description" })
            Assert.DoesNotContain(names, name => name.Contains(forbidden, StringComparison.OrdinalIgnoreCase));
        Assert.Equal(
            ["Id", "FileId", "Category", "Status", "RegisteredAtUtc", "CounterNoticeSubmittedAtUtc", "ResolvedAtUtc"],
            names
        );
    }

    [Fact]
    public async Task Lists_the_office_notices_with_status_filter_and_page_cap()
    {
        var tenant = Guid.NewGuid();
        var reader = new RecordingReader();

        var result = await ListDmcaNoticesHandler.Handle(
            new ListDmcaNoticesQuery(tenant, "counternoticesubmitted", Page: 2, PageSize: 1_000),
            reader,
            CancellationToken.None
        );

        Assert.True(result.IsSuccess);
        Assert.Equal(
            (tenant, DmcaNoticeStatus.CounterNoticeSubmitted, 2, ListDmcaNoticesQuery.MaxPageSize),
            reader.Asked
        );
    }

    [Fact]
    public async Task Rejects_unknown_status_and_bad_page()
    {
        var reader = new RecordingReader();

        var status = await ListDmcaNoticesHandler.Handle(
            new ListDmcaNoticesQuery(Guid.NewGuid(), "Deleted"),
            reader,
            CancellationToken.None
        );
        var page = await ListDmcaNoticesHandler.Handle(
            new ListDmcaNoticesQuery(Guid.NewGuid(), Page: 0),
            reader,
            CancellationToken.None
        );

        Assert.Equal(DmcaListErrors.InvalidStatus, status.Error);
        Assert.Equal(DmcaListErrors.InvalidPage, page.Error);
        Assert.Null(reader.Asked);
    }

    private sealed class RecordingReader : IDmcaNoticeListReader
    {
        public (Guid, DmcaNoticeStatus?, int, int)? Asked { get; private set; }

        public Task<DmcaNoticePage> ListAsync(
            Guid tenantId,
            DmcaNoticeStatus? status,
            int page,
            int pageSize,
            CancellationToken ct
        )
        {
            Asked = (tenantId, status, page, pageSize);
            return Task.FromResult(new DmcaNoticePage([], page, pageSize, 0));
        }
    }
}
