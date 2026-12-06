using System.Reflection;
using BuildingBlocks.Authorization;
using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Tenancy;
using BuildingBlocks.Web.ActorTypeAuthorization;
using BuildingBlocks.Web.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using TaxVision.Sms.Api.Controllers;
using TaxVision.Sms.Application.Platform;
using TaxVision.Sms.Application.Providers;
using TaxVision.Sms.Application.Webhooks.Commands;
using TaxVision.Sms.Domain.Messages;
using TaxVision.Sms.Domain.Rates;
using TaxVision.Sms.Domain.ValueObjects;
using TaxVision.Sms.Infrastructure.Persistence;
using TaxVision.Sms.Infrastructure.Persistence.Platform;
using TaxVision.Sms.Infrastructure.Persistence.Repositories;
using TaxVision.Sms.Tests.Fakes;

namespace TaxVision.Sms.Tests.Platform;

/// <summary>
/// Coste de SMS: cada mensaje guarda sus segmentos y un coste estimado con la tarifa en base; el precio real del
/// proveedor, si llega en el estado, también. La consola lo ve en el uso y cambia las tarifas con motivo.
/// </summary>
public sealed class SmsCostTests
{
    private static readonly DateTime Now = new(2026, 12, 4, 12, 0, 0, DateTimeKind.Utc);
    private static readonly Guid Operator = Guid.NewGuid();
    private static readonly PlatformOperatorStamp Stamp = new(Operator, "203.0.113.7", "trace-ops");

    [Fact]
    public void A_new_message_keeps_its_segments_and_the_estimated_cost()
    {
        var message = Message(new string('a', 161), pricePerSegmentUsd: 0.0083m);

        Assert.Equal((2, 0.0166m), (message.Segments, message.EstimatedCostUsd));
    }

    [Fact]
    public void The_provider_price_is_stored_as_a_positive_amount_with_its_currency()
    {
        var message = Message("hi");

        Assert.True(message.RecordProviderCost(-0.00790m, "usd", Now));
        Assert.False(message.RecordProviderCost(-0.00790m, "USD", Now));
        Assert.False(message.RecordProviderCost(0.01m, "dollars", Now));
        Assert.Equal((0.0079m, "USD"), (message.ProviderCost, message.ProviderCostCurrency));
    }

    [Theory]
    [InlineData("+15551234567", 0.0083)]
    [InlineData("+525512345678", 0.05)]
    [InlineData("+447700900123", 0.01)]
    public void The_longest_matching_prefix_sets_the_rate(string to, decimal expected)
    {
        SmsRate[] rates = [Rate("*", 0.01m), Rate("1", 0.0083m), Rate("52", 0.05m), Rate("5", 0.9m)];

        Assert.Equal(expected, SmsRateCard.PriceFor(to, rates));
    }

    [Fact]
    public async Task A_delivery_receipt_with_a_price_records_the_actual_cost()
    {
        var message = Message("hi");
        message.MarkAccepted("prov-1", Now);
        var messages = new FakeSmsMessageRepository();
        messages.SeedForProviderMessageId(message);
        var provider = new FakeSmsProvider
        {
            DeliveryUpdate = new SmsDeliveryUpdate(
                "prov-1",
                "delivered",
                SmsCanonicalStatus.Delivered,
                null,
                null,
                -0.0079m,
                "USD"
            ),
        };

        var result = await ProcessDeliveryReceiptHandler.Handle(
            new ProcessDeliveryReceiptCommand("fake", "{}", "sig"),
            new FakeSmsAdapterFactory(provider),
            new FakeSmsWebhookSecrets(),
            new FakeProcessedWebhookRepository(),
            new FakePendingDeliveryReceiptRepository(),
            messages,
            new FakeUnitOfWork(),
            new FakeMessageBus(),
            NullLogger<ProcessDeliveryReceiptCommand>.Instance,
            CancellationToken.None
        );

        Assert.True(result.IsSuccess);
        Assert.Equal((SmsMessageStatus.Delivered, 0.0079m), (message.Status, message.ProviderCost));
    }

    [Fact]
    public async Task Usage_returns_segments_and_estimated_and_actual_cost_of_what_reached_the_provider()
    {
        await using var db = NewDb();
        var tenant = Guid.NewGuid();
        var sent = Message(new string('a', 161), 0.0083m, tenant);
        sent.MarkAccepted("prov-1", Now);
        sent.RecordProviderCost(-0.02m, "USD", Now);
        var other = Message("hi", 0.0083m, tenant);
        other.MarkAccepted("prov-2", Now);
        // Suprimido: nunca salió, no cuesta.
        var suppressed = Message("hi", 0.0083m, tenant);
        suppressed.MarkSuppressed("STOP", Now);
        db.SmsMessages.AddRange(sent, other, suppressed);
        await db.SaveChangesAsync();

        var summary = await GetSmsPlatformSummaryHandler.Handle(
            new GetSmsPlatformSummaryQuery(),
            new SmsPlatformReadService(db),
            new FixedClock(Now.AddHours(1)),
            CancellationToken.None
        );

        Assert.Equal(
            (3, 0.0249m, 0.02m),
            (summary.Totals.Segments, summary.Totals.EstimatedCostUsd, summary.Totals.ActualCostUsd)
        );
        Assert.Equal(0.0249m, summary.Tenants.Single().Counts.EstimatedCostUsd);
    }

    [Fact]
    public async Task Setting_rates_replaces_the_card_and_records_the_operator_audit_after_saving()
    {
        await using var db = NewDb();
        db.SmsRates.Add(Rate("*", 0.0083m));
        await db.SaveChangesAsync();
        var bus = new FakeMessageBus();
        var savedBeforePublish = false;
        bus.OnPublish = _ => savedBeforePublish = db.SmsRates.Any(r => r.DestinationPrefix == "52");

        var result = await SetAsync(db, bus, [new("*", 0.009m), new("52", 0.05m)], "Provider raised prices");

        Assert.True(result.IsSuccess);
        Assert.Equal(["*", "52"], result.Value.Rates.Select(r => r.DestinationPrefix));
        Assert.Equal(0.009m, db.SmsRates.Single(r => r.DestinationPrefix == "*").PricePerSegmentUsd);
        var audit = Assert.Single(bus.Published.OfType<PlatformOperatorActionRecordedIntegrationEvent>());
        Assert.Equal(
            ("sms.rates_changed", "SmsRates", "Provider raised prices"),
            (audit.Action, audit.ResourceType, audit.Reason)
        );
        Assert.Contains("0.0083", audit.BeforeJson);
        Assert.Contains("0.05", audit.AfterJson);
        Assert.True(savedBeforePublish);
    }

    [Fact]
    public async Task Sending_the_same_card_again_is_a_no_op_without_audit()
    {
        await using var db = NewDb();
        db.SmsRates.Add(Rate("*", 0.0083m));
        await db.SaveChangesAsync();
        var bus = new FakeMessageBus();

        var result = await SetAsync(db, bus, [new("*", 0.0083m)], "Replay of the same change");

        Assert.True(result.IsSuccess);
        Assert.Empty(bus.Published);
    }

    [Theory]
    [InlineData("1", "0.01", "Valid reason text", "SmsRate.BaseRequired")]
    [InlineData("*,1x", "0.01", "Valid reason text", "SmsRate.InvalidPrefix")]
    [InlineData("*,1,1", "0.01", "Valid reason text", "SmsRate.DuplicatePrefix")]
    [InlineData("*", "-0.01", "Valid reason text", "SmsRate.InvalidPrice")]
    [InlineData("*", "0.01", "short", "Platform.ReasonInvalid")]
    public async Task Invalid_cards_are_rejected_before_touching_rates(
        string prefixes,
        string price,
        string reason,
        string code
    )
    {
        await using var db = NewDb();
        var bus = new FakeMessageBus();
        var rates = prefixes.Split(',').Select(p => new SmsRateInput(p, decimal.Parse(price))).ToList();

        var result = await SetAsync(db, bus, rates, reason);

        Assert.Equal(code, result.Error.Code);
        Assert.Empty(db.SmsRates);
        Assert.Empty(bus.Published);
    }

    [Fact]
    public void Rates_endpoints_use_config_read_and_their_own_permission_with_a_recent_sign_in()
    {
        Assert.Equal([PlatformPermissions.ConfigRead], Permissions(nameof(SmsAdminController.GetRates)));
        Assert.Equal([PlatformPermissions.CostRatesManage], Permissions(nameof(SmsAdminController.SetRates)));
        Assert.NotNull(
            typeof(SmsAdminController)
                .GetMethod(nameof(SmsAdminController.SetRates))!
                .GetCustomAttribute<RequireRecentAuthenticationAttribute>()
        );
    }

    [Fact]
    public void Rate_and_usage_dtos_carry_no_numbers_or_texts()
    {
        string[] forbidden = ["To", "Phone", "Body", "RecipientName", "CustomerId", "FailureReason"];
        foreach (var dto in new[] { typeof(SmsRateItem), typeof(SmsRatesResponse), typeof(SmsCounts) })
            Assert.DoesNotContain(dto.GetProperties(), p => forbidden.Contains(p.Name));
    }

    private static Task<BuildingBlocks.Results.Result<SmsRatesResponse>> SetAsync(
        SmsDbContext db,
        FakeMessageBus bus,
        IReadOnlyList<SmsRateInput> rates,
        string reason
    ) =>
        SetSmsRatesHandler.Handle(
            new SetSmsRatesCommand(rates, reason, Operator, Stamp),
            new SmsRateRepository(db),
            db,
            bus,
            new FixedClock(Now),
            CancellationToken.None
        );

    private static SmsMessage Message(string body, decimal? pricePerSegmentUsd = null, Guid? tenant = null) =>
        SmsMessage
            .Create(
                tenant ?? Guid.NewGuid(),
                Guid.NewGuid(),
                PhoneE164.Create("+18095551234").Value,
                SmsBody.Create(body).Value,
                Guid.NewGuid().ToString("N"),
                "corr",
                Guid.NewGuid(),
                "fake",
                "docs",
                [],
                Now,
                pricePerSegmentUsd: pricePerSegmentUsd
            )
            .Value;

    private static SmsRate Rate(string prefix, decimal price) => SmsRate.Create(prefix, price, null, Now).Value;

    private static SmsDbContext NewDb() =>
        new(
            new DbContextOptionsBuilder<SmsDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options,
            new NoTenant()
        );

    private static string[] Permissions(string action) =>
        typeof(SmsAdminController)
            .GetMethod(action)!
            .GetCustomAttributes<HasPermissionAttribute>(inherit: true)
            .Select(a => a.Policy![HasPermissionAttribute.PolicyPrefix.Length..])
            .ToArray();

    private sealed class FixedClock(DateTime utcNow) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(utcNow, TimeSpan.Zero);
    }

    private sealed class NoTenant : ITenantContext
    {
        public Guid TenantId => Guid.Empty;
        public bool HasTenant => false;

        public void SetTenant(Guid id) { }
    }
}
