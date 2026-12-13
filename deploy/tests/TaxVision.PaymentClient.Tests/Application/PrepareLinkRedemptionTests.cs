using BuildingBlocks.Results;
using BuildingBlocks.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using TaxVision.PaymentClient.Application.PaymentLinks.Commands.RedeemPaymentLink;
using TaxVision.PaymentClient.Domain.PaymentLinks;
using TaxVision.PaymentClient.Domain.RateLimiting;
using TaxVision.PaymentClient.Domain.TenantPaymentConfigs;
using TaxVision.PaymentClient.Domain.Tenants;
using TaxVision.PaymentClient.Domain.ValueObjects;
using TaxVision.PaymentClient.Infrastructure.Persistence;
using TaxVision.PaymentClient.Infrastructure.Persistence.Repositories;

namespace TaxVision.PaymentClient.Tests.Application;

/// <summary>GAP-45: el link público de una oficina suspendida o sin plan no se paga, con un error que no dice por qué.</summary>
public sealed class PrepareLinkRedemptionTests
{
    private static readonly DateTime NowUtc = DateTime.UtcNow;

    private readonly string _dbName = Guid.NewGuid().ToString();
    private readonly PaymentClientDbContext _db;
    private readonly RecordingPaymentProvider _stripe = new(
        new(PaymentProviderCode.Stripe, "Stripe", "Publishable key", "Secret key", true, false)
    );
    private readonly Guid _tenantId = Guid.NewGuid();

    public PrepareLinkRedemptionTests() => _db = InMemoryPaymentClient.CreateDb(_dbName);

    [Fact]
    public async Task Suspended_office_link_is_not_payable()
    {
        var link = await SeedAsync(office => office.ApplyStatusChange("Suspended", isActive: false, NowUtc));

        var result = await RedeemAsync(link);

        AssertOfficeUnavailable(result);
    }

    [Fact]
    public async Task Office_without_plan_link_is_not_payable()
    {
        var link = await SeedAsync(enabledModules: []);

        var result = await RedeemAsync(link);

        AssertOfficeUnavailable(result);
    }

    [Fact]
    public async Task Active_office_with_plan_link_stays_payable()
    {
        var link = await SeedAsync(enabledModules: ["signatures"]);

        var result = await RedeemAsync(link);

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Code : null);
        Assert.Single(_stripe.Requests);
    }

    [Fact]
    public async Task Office_without_plan_projection_yet_stays_payable()
    {
        // Consistencia eventual: sin proyección del plan no se corta a nadie.
        var link = await SeedAsync();

        var result = await RedeemAsync(link);

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Code : null);
    }

    private void AssertOfficeUnavailable(Result<RedeemPaymentLinkResponse> result)
    {
        Assert.True(result.IsFailure);
        Assert.Equal("PaymentLink.OfficeUnavailable", result.Error.Code);
        Assert.DoesNotContain("suspend", result.Error.Message, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("plan", result.Error.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(_stripe.Requests);
        Assert.Empty(_db.TenantPayments.IgnoreQueryFilters());
    }

    private async Task<Result<RedeemPaymentLinkResponse>> RedeemAsync(PaymentLink link)
    {
        await using var db = InMemoryPaymentClient.CreateDb(_dbName);
        return await TestChargeFlow.RedeemAsync(
            new RedeemPaymentLinkCommand(
                link.IssuedToken!.Value,
                PaymentProviderCode.Stripe,
                "card-token",
                ReceiptEmail: null
            ),
            new PaymentLinkRepository(db),
            new TenantPaymentRepository(db),
            new TenantPaymentConfigRepository(db),
            InMemoryPaymentClient.FakeAdapters(_stripe),
            new PrefixSecretProtector(),
            new PaymentAuditLogWriter(db),
            db,
            InMemoryPaymentClient.RecordingBus([]),
            new NoOpPaymentClientMetrics(),
            new FixedCorrelationContext(),
            NullLogger<PaymentLink>.Instance,
            CancellationToken.None,
            new OfficePaymentAvailability(db)
        );
    }

    private async Task<PaymentLink> SeedAsync(Action<Tenant>? office = null, string[]? enabledModules = null)
    {
        var tenant = Tenant
            .Register(_tenantId, "Acme Tax Office", "acme-tax", TenantKind.Customer, "Etc/UTC", NowUtc)
            .Value;
        office?.Invoke(tenant);
        _db.Tenants.Add(tenant);

        if (enabledModules is not null)
        {
            var projection = TenantPlanCodeProjection.Create(_tenantId, "enterprise", 1);
            projection.ApplyIfNewer("enterprise", 1, enabledModules);
            _db.TenantPlanCodeProjections.Add(projection);
        }

        var stripe = TenantPaymentConfig
            .Create(
                _tenantId,
                PaymentProviderCode.Stripe,
                TenantPaymentMode.DirectApiKeys,
                "pk_test_office",
                StatementDescriptor.Create("ACME TAX SVC").Value,
                NowUtc
            )
            .Value;
        stripe.UpdateSecrets(
            EncryptedSecret.Create(new PrefixSecretProtector().Protect("sk_test_office")).Value,
            null,
            Guid.Empty,
            NowUtc
        );
        stripe.MarkActive(Guid.Empty, NowUtc);
        _db.TenantPaymentConfigs.Add(stripe);

        var link = PaymentLink
            .Create(
                _tenantId,
                null,
                Money.Create(2500, "USD").Value,
                PaymentPurpose.Create(PaymentPurposeKind.Other, null).Value,
                PaymentLinkToken.Generate(),
                TimeSpan.FromDays(7),
                Guid.Empty,
                NowUtc
            )
            .Value;
        _db.PaymentLinks.Add(link);

        await _db.SaveChangesAsync();
        return link;
    }
}
