using BuildingBlocks.Tenancy;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using TaxVision.PaymentApp.Application.Admin.Queries;
using TaxVision.PaymentApp.Domain.Audit;
using TaxVision.PaymentApp.Domain.ProviderCustomers;
using TaxVision.PaymentApp.Domain.SaaSPayments;
using TaxVision.PaymentApp.Domain.ValueObjects;
using TaxVision.PaymentApp.Infrastructure.Persistence;
using TaxVision.PaymentApp.Infrastructure.Persistence.Repositories;

namespace TaxVision.PaymentApp.Tests.Integration;

/// <summary>
/// Lecturas de la consola contra el SQL Server local: total y página, sumas por mes de pago y de reembolso, y
/// conteos por estado. Usa un año lejano (2003) para no mezclarse con datos locales.
/// </summary>
public sealed class SaaSPaymentAdminReaderIntegrationTests : IAsyncLifetime
{
    private static readonly DateTime February = new(2003, 2, 10, 12, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime March = new(2003, 3, 5, 12, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime YearStart = new(2003, 1, 1, 0, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime YearEnd = new(2004, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    private readonly string _connectionString = PaymentAppWolverineHost.Connection;
    private readonly Guid _tenantId = Guid.NewGuid();

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        // Solo las filas de este tenant.
        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText =
            "DELETE FROM dbo.PaymentAuditEntries WHERE TenantId = @tenant; "
            + "DELETE FROM dbo.TenantSavedPaymentMethods WHERE TenantId = @tenant; "
            + "DELETE FROM dbo.TenantProviderCustomers WHERE TenantId = @tenant; "
            + "DELETE FROM dbo.RefundLines WHERE TenantId = @tenant; "
            + "DELETE a FROM dbo.SaaSPaymentAttempts a JOIN dbo.SaaSPayments p ON p.Id = a.SaaSPaymentId WHERE p.TenantId = @tenant; "
            + "DELETE FROM dbo.SaaSPayments WHERE TenantId = @tenant;";
        command.Parameters.AddWithValue("@tenant", _tenantId);
        await command.ExecuteNonQueryAsync();
    }

    [Fact]
    public async Task Reads_totals_sums_and_counts_from_sql()
    {
        var paid = Payment("paid");
        paid.MarkProcessing(Reference(), "processing", null, Guid.Empty, February);
        Assert.True(paid.MarkSucceeded(February, Guid.Empty).IsSuccess);
        Assert.True(paid.RefundPartial(Money.Create(1000, "USD").Value, "Goodwill", Guid.NewGuid(), March).IsSuccess);

        var failed = Payment("failed");
        Assert.True(
            failed
                .MarkFailed("card_declined", "raw provider text", DunningDecision.RetryAt(March), Guid.Empty, February)
                .IsSuccess
        );

        await using (var write = CreateContext())
        {
            write.SaaSPayments.AddRange(paid, failed);
            await write.SaveChangesAsync();
        }

        await using var read = CreateContext();
        var reader = new SaaSPaymentAdminReader(read);

        var (items, total) = await reader.SearchAsync(
            new SaaSPaymentAdminFilter(_tenantId, null, null, null, null, SaaSPaymentDateField.Created),
            page: 1,
            pageSize: 1
        );
        Assert.Equal(2, total);
        Assert.Single(items);

        var (byPaid, paidTotal) = await reader.SearchAsync(
            new SaaSPaymentAdminFilter(_tenantId, null, null, YearStart, YearEnd, SaaSPaymentDateField.Paid),
            1,
            10
        );
        Assert.Equal(1, paidTotal);
        Assert.Equal(paid.Id, Assert.Single(byPaid).Id);

        var gross = await reader.SumPaidAsync(YearStart, YearEnd);
        Assert.Contains(
            gross,
            r =>
                r is { Year: 2003, Month: 2, Type: SaaSPaymentType.SubscriptionRenewal, Currency: "USD" }
                && r.AmountCents >= 4900
        );

        var refunded = await reader.SumRefundedAsync(YearStart, YearEnd);
        Assert.Contains(refunded, r => r is { Year: 2003, Month: 3, Currency: "USD" } && r.AmountCents >= 1000);

        var counts = await reader.CountByStatusAsync(YearStart, YearEnd);
        Assert.True(counts.PartiallyRefunded >= 1);
        Assert.True(counts.InDunning >= 1);
    }

    [Fact]
    public async Task Reads_saved_methods_and_payment_audit_across_tenants()
    {
        var paymentId = Guid.NewGuid();
        var customer = TenantProviderCustomer
            .Register(
                _tenantId,
                PaymentProviderCode.Stripe,
                ProviderCustomerReference.Create(PaymentProviderCode.Stripe, $"cus_reader_{Guid.NewGuid():N}").Value,
                "reader@example.test",
                February
            )
            .Value;
        Assert.True(
            customer
                .AttachPaymentMethod($"pm_reader_{Guid.NewGuid():N}", "visa", "4242", 12, 2030, true, February)
                .IsSuccess
        );
        var audit = PaymentAuditEntry
            .Create(
                _tenantId,
                "SaaSPayment",
                paymentId,
                PaymentAuditAction.SaaSPaymentCreated,
                Guid.Empty,
                "System",
                February,
                null,
                null,
                null,
                "{}",
                null
            )
            .Value;

        await using (var write = CreateContext())
        {
            write.TenantProviderCustomers.Add(customer);
            write.AuditEntries.Add(audit);
            await write.SaveChangesAsync();
        }

        // Sin tenant ambiental: la consola lee cualquier oficina.
        await using var read = CreateContext(withTenant: false);
        var reader = new SaaSPaymentAdminReader(read);

        var method = Assert.Single(await reader.ListSavedMethodsAsync(_tenantId));
        Assert.Equal(PaymentProviderCode.Stripe, method.Provider);
        Assert.Equal("4242", method.Method.Last4);

        var entry = Assert.Single(await reader.ListAuditAsync(paymentId));
        Assert.Equal(PaymentAuditAction.SaaSPaymentCreated, entry.Action);
    }

    private SaaSPayment Payment(string label) =>
        SaaSPayment
            .Create(
                _tenantId,
                IdempotencyKey.Create($"admin-reader-{label}-{Guid.NewGuid():N}").Value,
                Money.Create(4900, "USD").Value,
                SaaSPaymentType.SubscriptionRenewal,
                Guid.NewGuid(),
                PaymentProviderCode.Stripe,
                StatementDescriptor.Create("TAXVISION SAAS").Value,
                Guid.Empty,
                February
            )
            .Value;

    private static ExternalPaymentReference Reference() =>
        ExternalPaymentReference.Create(PaymentProviderCode.Stripe, $"pi_reader_{Guid.NewGuid():N}").Value;

    private PaymentAppDbContext CreateContext(bool withTenant = true)
    {
        var tenant = new TestTenantContext();
        if (withTenant)
            tenant.SetTenant(_tenantId);
        return new PaymentAppDbContext(
            new DbContextOptionsBuilder<PaymentAppDbContext>().UseSqlServer(_connectionString).Options,
            tenant
        );
    }

    private sealed class TestTenantContext : ITenantContext
    {
        private Guid? _tenantId;
        public Guid TenantId => _tenantId ?? Guid.Empty;
        public bool HasTenant => _tenantId.HasValue;

        public void SetTenant(Guid tenantId) => _tenantId = tenantId;
    }
}
