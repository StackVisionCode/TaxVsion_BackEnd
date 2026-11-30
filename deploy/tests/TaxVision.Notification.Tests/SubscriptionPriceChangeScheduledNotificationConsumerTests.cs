using BuildingBlocks.Common;
using BuildingBlocks.Messaging.SubscriptionIntegrationEvents;
using Microsoft.Extensions.Logging.Abstractions;
using TaxVision.Notification.Application.Abstractions;
using TaxVision.Notification.Application.Consumers;
using TaxVision.Notification.Domain.Catalog;
using TaxVision.Notification.Tests.TestDoubles;

namespace TaxVision.Notification.Tests;

/// <summary>
/// PRC-06: cuando una migración agenda un precio nuevo de un add-on o de un tipo de asiento, cada administrador de la
/// oficina recibe un aviso en su idioma, una sola vez. Los planes no: siguen con el aviso de cambio de condiciones.
/// </summary>
public sealed class SubscriptionPriceChangeScheduledNotificationConsumerTests
{
    private static readonly Guid Office = Guid.Parse("20000000-0000-0000-0000-000000000007");
    private static readonly Guid Owner = Guid.Parse("11111111-1111-4111-8111-111111111117");
    private static readonly Guid Admin = Guid.Parse("11111111-1111-4111-8111-111111111118");
    private static readonly DateTime EffectiveAt = new(2026, 12, 29, 5, 0, 0, DateTimeKind.Utc);

    [Fact]
    public async Task An_add_on_price_change_reaches_every_office_admin_once()
    {
        var h = new Harness();
        var evt = Scheduled("AddOn", "storage.extra_10gb", "Storage +10 GB", "Monthly", 1);

        await h.HandleAsync(evt);
        await h.HandleAsync(evt);

        Assert.Equal(
            ["admin@office.test", "owner@office.test"],
            h.Gateway.Queued.Select(email => email.To).Distinct().Order().ToArray()
        );
        Assert.All(
            h.Gateway.Queued,
            email => Assert.Equal(NotificationKinds.SubscriptionStatusChanged, email.NotificationKind)
        );
        // El reenvío trae la misma clave por destinatario: el envío real lo deduplica.
        Assert.Equal(2, h.Gateway.Queued.Select(email => email.IdempotencyKey).Distinct().Count());
        Assert.Single(h.Gateway.Queued.Select(email => email.RelatedEventId).Distinct());
        Assert.All(h.Gateway.Queued, email => Assert.StartsWith(evt.EventId.ToString("N"), email.IdempotencyKey));

        var variables = h.Scribe.LastVariables;
        Assert.Equal("subscription.price_change_scheduled.v1", h.Scribe.LastEventKey);
        Assert.Equal("Storage +10 GB", variables["concept_name"]);
        Assert.Equal("1", variables["quantity"]);
        Assert.Equal("Monthly", variables["billing_cycle"]);
        Assert.Equal("$29.00", variables["current_amount"]);
        Assert.Equal("$34.00", variables["new_amount"]);
        Assert.Equal(
            EffectiveAt.ToString("O"),
            Assert.IsType<Dictionary<string, object?>>(variables["effective_date"])["$instant"]
        );
    }

    [Fact]
    public async Task A_seat_price_change_reads_in_the_admin_language()
    {
        var h = new Harness(language: "es");

        await h.HandleAsync(Scheduled("Seat", "Standard", "Standard seat", "Yearly", 3));

        var variables = h.Scribe.LastVariables;
        Assert.Equal("Asiento estándar", variables["concept_name"]);
        Assert.Equal("3", variables["quantity"]);
        Assert.Equal("Anual", variables["billing_cycle"]);
    }

    [Fact]
    public async Task A_plan_price_change_is_left_to_the_plan_terms_email()
    {
        var h = new Harness();

        await h.HandleAsync(Scheduled("Plan", "pro", "Pro", "Monthly", 1));

        Assert.Empty(h.Gateway.Queued);
        Assert.Equal(0, h.Scribe.Calls);
    }

    [Fact]
    public async Task An_event_without_an_office_is_ignored()
    {
        var h = new Harness();

        await h.HandleAsync(
            Scheduled("AddOn", "storage.extra_10gb", "Storage +10 GB", "Monthly", 1) with
            {
                TenantId = Guid.Empty,
            }
        );

        Assert.Empty(h.Gateway.Queued);
    }

    private static SubscriptionPriceChangeScheduledIntegrationEvent Scheduled(
        string kind,
        string code,
        string name,
        string cycle,
        int quantity
    ) =>
        new()
        {
            TenantId = Office,
            CorrelationId = "corr-price",
            ConceptKind = kind,
            ConceptCode = code,
            ConceptName = name,
            BillingCycle = cycle,
            CurrentAmountCents = 2_900,
            NewAmountCents = 3_400,
            Currency = "USD",
            Quantity = quantity,
            EffectiveAtUtc = EffectiveAt,
            MigrationId = Guid.NewGuid(),
        };

    private sealed class Harness(string language = "en")
    {
        public RecordingEmailGateway Gateway { get; } = new();
        private NotificationDispatcherHarness? dispatcher;

        public NotificationDispatcherHarness Dispatcher => dispatcher ??= new(emailGateway: Gateway);
        public RecordingScribeRenderClient Scribe { get; } = new();

        public Task HandleAsync(SubscriptionPriceChangeScheduledIntegrationEvent evt) =>
            SubscriptionPriceChangeScheduledNotificationConsumer.Handle(
                evt,
                Dispatcher.Dispatcher,
                new FixedOffices(Owner, Admin, Owner),
                new AdminEmails(),
                Scribe,
                new FixedRecipientLocale(language),
                new PassThroughCorrelation(),
                NullLogger<SubscriptionPriceChangeScheduledIntegrationEvent>.Instance,
                default
            );
    }

    private sealed class AdminEmails : IUserEmailResolver
    {
        public Task<string?> ResolveAsync(Guid tenantId, Guid userId, CancellationToken ct = default) =>
            Task.FromResult<string?>(
                userId == Owner ? "owner@office.test"
                : userId == Admin ? "admin@office.test"
                : null
            );
    }

    private sealed class PassThroughCorrelation : ICorrelationContext
    {
        public string CorrelationId { get; private set; } = string.Empty;

        public void Set(string correlationId) => CorrelationId = correlationId;

        public IDisposable Push(string correlationId)
        {
            CorrelationId = correlationId;
            return new Scope();
        }

        private sealed class Scope : IDisposable
        {
            public void Dispose() { }
        }
    }
}
