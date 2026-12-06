using TaxVision.PaymentClient.Application.Admin.Queries;
using TaxVision.PaymentClient.Application.Platform;
using TaxVision.PaymentClient.Infrastructure.Persistence;
using TaxVision.PaymentClient.Infrastructure.Persistence.Repositories;
using TaxVision.PaymentClient.Tests.TestDoubles;

namespace TaxVision.PaymentClient.Tests.Application;

/// <summary>
/// V2-F2-L06: los listados y el export de pagos de clientes finales son lecturas sensibles cuando las hace un operador
/// (B S-5). Se registra una vez por consulta, con el filtro de oficina y el conteo, nunca las filas.
/// </summary>
public sealed class SearchTenantPaymentsAdminOperatorAuditTests
{
    private readonly PaymentClientDbContext _db = InMemoryPaymentClient.CreateDb(Guid.NewGuid().ToString());
    private readonly List<object> _published = [];

    [Fact]
    public async Task Operator_list_of_one_office_is_a_sensitive_read()
    {
        var tenantId = Guid.NewGuid();

        var result = await SearchAsync(
            new SearchTenantPaymentsAdminQuery(tenantId, null, null, null, 1, 50, OperatorStamps.Operator)
        );

        Assert.True(result.IsSuccess);
        var audit = OperatorStamps.SingleAudit(_published);
        Assert.Equal(PaymentClientOperatorAudit.PaymentsViewed, audit.Action);
        Assert.True(audit.IsSensitiveRead);
        Assert.Equal(tenantId, audit.TargetTenantId);
        Assert.Contains("\"rows\":0", audit.AfterJson);
    }

    [Fact]
    public async Task Operator_export_records_its_own_action()
    {
        await SearchAsync(
            new SearchTenantPaymentsAdminQuery(null, null, null, null, 1, 5000, OperatorStamps.Operator, IsExport: true)
        );

        var audit = OperatorStamps.SingleAudit(_published);
        Assert.Equal(PaymentClientOperatorAudit.PaymentsExported, audit.Action);
        Assert.True(audit.IsSensitiveRead);
        Assert.Null(audit.TargetTenantId);
    }

    [Fact]
    public async Task Without_stamp_nothing_is_recorded()
    {
        await SearchAsync(new SearchTenantPaymentsAdminQuery(null, null, null, null, 1, 50));

        OperatorStamps.NoAudit(_published);
    }

    private Task<BuildingBlocks.Results.Result<BuildingBlocks.Common.PagedResult<TenantPaymentAdminResponse>>> SearchAsync(
        SearchTenantPaymentsAdminQuery query
    ) =>
        SearchTenantPaymentsAdminHandler.Handle(
            query,
            new TenantPaymentAdminReader(_db),
            _db,
            InMemoryPaymentClient.RecordingBus(_published),
            CancellationToken.None
        );
}
