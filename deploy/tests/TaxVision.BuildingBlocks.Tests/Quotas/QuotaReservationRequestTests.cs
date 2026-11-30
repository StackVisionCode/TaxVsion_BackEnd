using BuildingBlocks.Quotas;
using Xunit;

namespace TaxVision.BuildingBlocks.Tests.Quotas;

/// <summary>Una reserva lleva oficina, clave, período, cantidad positiva, operación y límite (nulo = ilimitado).</summary>
public sealed class QuotaReservationRequestTests
{
    private static readonly Guid Tenant = Guid.NewGuid();

    [Fact]
    public void A_complete_request_is_valid_and_defaults_to_enforce()
    {
        var request = QuotaReservationRequest.Create(
            Tenant,
            "signature.requests_per_period",
            "2026-11-15",
            1,
            "request-1",
            limit: 25
        );

        Assert.True(request.IsSuccess);
        Assert.Equal(QuotaEnforcementMode.Enforce, request.Value.Mode);
        Assert.Equal(25, request.Value.Limit);
        Assert.Null(request.Value.ExpiresAtUtc);
    }

    [Fact]
    public void A_null_limit_is_unlimited()
    {
        var request = QuotaReservationRequest.Create(Tenant, "k", "2026-11-15", 3, "op", limit: null);

        Assert.True(request.IsSuccess);
        Assert.True(request.Value.IsUnlimited);
    }

    [Theory]
    [InlineData(0L)]
    [InlineData(-1L)]
    public void The_amount_must_be_positive(long amount)
    {
        var request = QuotaReservationRequest.Create(Tenant, "k", "2026-11-15", amount, "op", limit: 10);

        Assert.Equal(QuotaErrors.InvalidRequestCode, request.Error.Code);
        Assert.Equal("amount", request.Error.Params!["field"]);
    }

    [Fact]
    public void A_negative_limit_is_rejected()
    {
        var request = QuotaReservationRequest.Create(Tenant, "k", "2026-11-15", 1, "op", limit: -1);

        Assert.Equal("limit", request.Error.Params!["field"]);
    }

    [Theory]
    [InlineData("", "2026-11-15", "op", "key")]
    [InlineData("k", " ", "op", "periodKey")]
    [InlineData("k", "2026-11-15", "", "operationId")]
    public void Key_period_and_operation_are_required(string key, string periodKey, string operationId, string field)
    {
        var request = QuotaReservationRequest.Create(Tenant, key, periodKey, 1, operationId, limit: 10);

        Assert.Equal(field, request.Error.Params!["field"]);
    }

    [Fact]
    public void The_tenant_is_required()
    {
        var request = QuotaReservationRequest.Create(Guid.Empty, "k", "2026-11-15", 1, "op", limit: 10);

        Assert.Equal("tenantId", request.Error.Params!["field"]);
    }

    [Fact]
    public void An_operation_id_longer_than_the_column_is_rejected()
    {
        var request = QuotaReservationRequest.Create(Tenant, "k", "2026-11-15", 1, new string('x', 129), limit: 10);

        Assert.Equal("operationId", request.Error.Params!["field"]);
    }
}
