using BuildingBlocks.Results;
using TaxVision.PaymentApp.Application.Abstractions;
using TaxVision.PaymentApp.Application.Admin.Queries;
using TaxVision.PaymentApp.Application.Platform;
using TaxVision.PaymentApp.Domain.Audit;
using TaxVision.PaymentApp.Domain.ProviderCustomers;
using TaxVision.PaymentApp.Domain.SaaSPayments;
using TaxVision.PaymentApp.Domain.ValueObjects;
using TaxVision.PaymentApp.Tests.TestDoubles;

namespace TaxVision.PaymentApp.Tests.Application;

/// <summary>Detalle de un cobro, recibo, auditoría y métodos guardados vistos desde la plataforma, sin PII de pago.</summary>
public sealed class SavedPaymentMethodAdminResponseTests
{
    [Fact]
    public void Has_no_reference_or_token() =>
        Assert.Empty(PaymentPii.ForbiddenProperties(typeof(SavedPaymentMethodAdminResponse)));

    [Fact]
    public void Payment_detail_has_no_payment_secrets() =>
        Assert.Empty(
            PaymentPii.ForbiddenProperties(
                typeof(SaaSPaymentAdminDetailResponse),
                "ProviderResponseBody",
                "ProviderIdempotencyKey"
            )
        );

    [Fact]
    public async Task Methods_are_masked_and_detached_ones_are_hidden()
    {
        var tenantId = Guid.NewGuid();
        var now = DateTime.UtcNow;
        var soon = now.AddDays(10);
        var current = TenantSavedPaymentMethod.Create(
            Guid.NewGuid(),
            tenantId,
            "pm_secret_1",
            "visa",
            "4242",
            soon.Month,
            soon.Year,
            true,
            now
        );
        var detached = TenantSavedPaymentMethod.Create(
            Guid.NewGuid(),
            tenantId,
            "pm_secret_2",
            "mastercard",
            "4444",
            12,
            now.Year + 3,
            false,
            now
        );
        detached.MarkDetached(now);

        var result = await ListTenantPaymentMethodsAdminHandler.Handle(
            new ListTenantPaymentMethodsAdminQuery(tenantId),
            new FakeSaaSPaymentAdminReader
            {
                Methods =
                [
                    new SavedMethodRow(PaymentProviderCode.Stripe, current),
                    new SavedMethodRow(PaymentProviderCode.Stripe, detached),
                ],
            },
            CancellationToken.None
        );

        var method = Assert.Single(result.Value);
        Assert.Equal("visa", method.Brand);
        Assert.Equal("4242", method.Last4);
        Assert.Equal("Stripe", method.ProviderCode);
        Assert.True(method.IsDefault);
        Assert.True(method.ExpiresWithin30Days);
    }

    [Fact]
    public async Task Detail_carries_lines_attempts_and_refunds()
    {
        var payment = PaidPayment();
        Assert.True(
            payment.RefundPartial(Money.Create(900, "USD").Value, "Goodwill", Guid.NewGuid(), DateTime.UtcNow).IsSuccess
        );

        var result = await GetSaaSPaymentAdminDetailHandler.Handle(
            new GetSaaSPaymentAdminDetailQuery(payment.Id),
            new FakeSaaSPaymentRepository { ByIdAnyTenant = payment },
            CancellationToken.None
        );

        Assert.True(result.IsSuccess);
        var detail = result.Value;
        Assert.Equal(payment.Id, detail.Id);
        Assert.Equal(900, detail.RefundedTotalCents);
        Assert.Single(detail.Attempts);
        Assert.Single(detail.Refunds);
        Assert.False(detail.HasReceipt);
    }

    [Fact]
    public async Task Detail_of_an_unknown_payment_is_not_found()
    {
        var result = await GetSaaSPaymentAdminDetailHandler.Handle(
            new GetSaaSPaymentAdminDetailQuery(Guid.NewGuid()),
            new FakeSaaSPaymentRepository(),
            CancellationToken.None
        );

        Assert.Equal("SaaSPayment.NotFound", result.Error.Code);
    }

    [Fact]
    public async Task Receipt_url_is_signed_for_the_file_owner_and_recorded_as_a_sensitive_read()
    {
        var payment = PaidPayment();
        var fileId = Guid.NewGuid();
        Assert.True(payment.AttachReceipt(fileId, DateTime.UtcNow).IsSuccess);
        var downloads = new CapturingDownloads();
        var bus = new CapturingMessageBus();

        var result = await GetSaaSPaymentReceiptUrlAdminHandler.Handle(
            new GetSaaSPaymentReceiptUrlAdminQuery(payment.Id, OperatorStamps.Operator),
            new FakeSaaSPaymentRepository { ByIdAnyTenant = payment },
            downloads,
            new FakeUnitOfWork(),
            bus,
            CancellationToken.None
        );

        Assert.True(result.IsSuccess);
        Assert.Equal((payment.TenantId, fileId), downloads.Requested);
        var audit = OperatorStamps.SingleAudit(bus.Published);
        Assert.Equal(PaymentAppOperatorAudit.ReceiptViewed, audit.Action);
        Assert.True(audit.IsSensitiveRead);
    }

    [Fact]
    public async Task Receipt_url_without_receipt_is_not_ready()
    {
        var result = await GetSaaSPaymentReceiptUrlAdminHandler.Handle(
            new GetSaaSPaymentReceiptUrlAdminQuery(Guid.NewGuid()),
            new FakeSaaSPaymentRepository { ByIdAnyTenant = PaidPayment() },
            new CapturingDownloads(),
            new FakeUnitOfWork(),
            new CapturingMessageBus(),
            CancellationToken.None
        );

        Assert.Equal("Receipt.NotReady", result.Error.Code);
    }

    [Fact]
    public async Task Audit_payloads_drop_payment_secrets()
    {
        var entry = PaymentAuditEntry
            .Create(
                Guid.NewGuid(),
                "TenantProviderCustomer",
                Guid.NewGuid(),
                PaymentAuditAction.PaymentMethodAttached,
                Guid.NewGuid(),
                "User",
                DateTime.UtcNow,
                null,
                null,
                null,
                """{"MethodReference":"pm_secret","Brand":"visa","Nested":{"FailureReason":"raw","Last4":"4242"}}""",
                "Attached"
            )
            .Value;

        var result = await ListPaymentAuditAdminHandler.Handle(
            new ListPaymentAuditAdminQuery(Guid.NewGuid()),
            new FakeSaaSPaymentAdminReader { AuditEntries = [entry] },
            CancellationToken.None
        );

        var row = Assert.Single(result.Value);
        Assert.DoesNotContain("pm_secret", row.AfterPayload);
        Assert.DoesNotContain("raw", row.AfterPayload);
        Assert.Contains("4242", row.AfterPayload);
        Assert.Empty(PaymentPii.ForbiddenProperties(typeof(PaymentAuditEntryAdminResponse)));
    }

    private static SaaSPayment PaidPayment()
    {
        var now = DateTime.UtcNow;
        var payment = SaaSPayment
            .Create(
                Guid.NewGuid(),
                IdempotencyKey.Create($"detail-{Guid.NewGuid():N}").Value,
                Money.Create(4900, "USD").Value,
                SaaSPaymentType.SubscriptionRenewal,
                Guid.NewGuid(),
                PaymentProviderCode.Stripe,
                StatementDescriptor.Create("TAXVISION SAAS").Value,
                Guid.Empty,
                now
            )
            .Value;
        payment.MarkProcessing(
            ExternalPaymentReference.Create(PaymentProviderCode.Stripe, $"pi_{Guid.NewGuid():N}").Value,
            "processing",
            "{\"raw\":true}",
            Guid.Empty,
            now
        );
        payment.MarkSucceeded(now, Guid.Empty);
        return payment;
    }

    private sealed class CapturingDownloads : IReceiptDownloadUrlClient
    {
        public (Guid TenantId, Guid FileId)? Requested { get; private set; }

        public Task<Result<ReceiptDownloadUrl>> GetAsync(Guid tenantId, Guid fileId, CancellationToken ct = default)
        {
            Requested = (tenantId, fileId);
            return Task.FromResult(
                Result.Success(
                    new ReceiptDownloadUrl(new Uri("https://files.test/r.pdf"), DateTime.UtcNow.AddMinutes(5))
                )
            );
        }
    }
}
