using TaxVision.PaymentApp.Application.Admin.Queries;
using TaxVision.PaymentApp.Tests.TestDoubles;

namespace TaxVision.PaymentApp.Tests.Application;

/// <summary>Listado de cobros de plataforma: tope de página 100, total y DTO sin PII de pago.</summary>
public sealed class SearchSaaSPaymentsAdminTests
{
    [Fact]
    public async Task Caps_page_size()
    {
        var reader = new FakeSaaSPaymentAdminReader { TotalCount = 1234 };

        var result = await SearchSaaSPaymentsAdminHandler.Handle(
            new SearchSaaSPaymentsAdminQuery(null, null, null, null, null, 1, 1000),
            reader,
            new FakeUnitOfWork(),
            new CapturingMessageBus(),
            CancellationToken.None
        );

        Assert.True(result.IsSuccess);
        Assert.Equal(SearchSaaSPaymentsAdminHandler.MaxPageSize, reader.RequestedPageSize);
        Assert.Equal(100, result.Value.Size);
        Assert.Equal(1234, result.Value.TotalCount);
    }

    [Fact]
    public async Task Export_keeps_its_own_cap()
    {
        var reader = new FakeSaaSPaymentAdminReader();

        await SearchSaaSPaymentsAdminHandler.Handle(
            new SearchSaaSPaymentsAdminQuery(null, null, null, null, null, 1, 9000, IsExport: true),
            reader,
            new FakeUnitOfWork(),
            new CapturingMessageBus(),
            CancellationToken.None
        );

        Assert.Equal(SearchSaaSPaymentsAdminHandler.MaxExportRows, reader.RequestedPageSize);
    }

    [Fact]
    public async Task Can_filter_by_paid_date()
    {
        var reader = new FakeSaaSPaymentAdminReader();

        await SearchSaaSPaymentsAdminHandler.Handle(
            new SearchSaaSPaymentsAdminQuery(
                null,
                null,
                null,
                DateTime.UtcNow.AddDays(-30),
                DateTime.UtcNow,
                1,
                50,
                DateField: SaaSPaymentDateField.Paid
            ),
            reader,
            new FakeUnitOfWork(),
            new CapturingMessageBus(),
            CancellationToken.None
        );

        Assert.Equal(SaaSPaymentDateField.Paid, reader.RequestedFilter!.DateField);
    }

    [Fact]
    public void Admin_response_has_no_payment_secrets_nor_raw_failure_reason() =>
        Assert.Empty(PaymentPii.ForbiddenProperties(typeof(SaaSPaymentAdminResponse)));
}
