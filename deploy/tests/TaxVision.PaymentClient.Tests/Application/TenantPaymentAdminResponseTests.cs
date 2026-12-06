using TaxVision.PaymentClient.Application.Admin.Queries;
using TaxVision.PaymentClient.Tests.TestDoubles;

namespace TaxVision.PaymentClient.Tests.Application;

/// <summary>El DTO de plataforma de cobros a clientes no lleva identificadores ni referencias de los clientes.</summary>
public sealed class TenantPaymentAdminResponseTests
{
    [Fact]
    public void Has_no_customer_identifiers() =>
        Assert.Empty(
            PaymentPii.ForbiddenProperties(
                typeof(TenantPaymentAdminResponse),
                "PurposeExternalReferenceId",
                "ExternalChargeReference",
                "ProviderChargeReferenceOnConnect",
                "Payer"
            )
        );

    [Fact]
    public void Stats_have_no_customer_identifiers() =>
        Assert.Empty(PaymentPii.ForbiddenProperties(typeof(ClientPaymentsStatsDto)));
}
