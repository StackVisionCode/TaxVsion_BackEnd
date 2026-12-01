using BuildingBlocks.Messaging.SubscriptionIntegrationEvents;
using TaxVision.Subscription.Application.Quotas;
using TaxVision.Subscription.Domain.Quotas;
using TaxVision.Subscription.Tests.TestDoubles;

namespace TaxVision.Subscription.Tests.Application;

/// <summary>
/// Inv. 08 F3: Subscription proyecta el modo que publica cada servicio dueño. Consumidor idempotente: un aviso repetido
/// no cambia nada y uno más viejo (fuera de orden) se descarta.
/// </summary>
public sealed class QuotaEnforcementModeChangedConsumerTests
{
    private static readonly DateTime Earlier = new(2026, 12, 1, 10, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime Later = Earlier.AddMinutes(5);

    [Fact]
    public async Task The_first_notice_creates_the_row_and_a_newer_one_replaces_its_mode()
    {
        var modes = new InMemoryQuotaModes();

        await HandleAsync(modes, Notice("Measure", Earlier));
        await HandleAsync(modes, Notice("Enforce", Later));

        var row = Assert.Single(modes.Rows);
        Assert.Equal(("signature.requests_per_period", QuotaEnforcementState.Enforce), (row.Key, row.Mode));
    }

    [Fact]
    public async Task An_older_notice_arriving_late_is_ignored_and_a_repeated_one_changes_nothing()
    {
        var modes = new InMemoryQuotaModes();
        var unitOfWork = new FakeUnitOfWork();

        await HandleAsync(modes, Notice("Enforce", Later), unitOfWork);
        await HandleAsync(modes, Notice("Measure", Earlier), unitOfWork);
        await HandleAsync(modes, Notice("Enforce", Later), unitOfWork);

        Assert.Equal(QuotaEnforcementState.Enforce, Assert.Single(modes.Rows).Mode);
        Assert.Equal(2, unitOfWork.SaveChangesCallCount);
    }

    [Fact]
    public async Task An_unknown_mode_is_not_projected()
    {
        var modes = new InMemoryQuotaModes();

        await HandleAsync(modes, Notice("Sometimes", Later));

        Assert.Empty(modes.Rows);
    }

    private static QuotaEnforcementModeChangedIntegrationEvent Notice(string mode, DateTime changedAtUtc) =>
        QuotaEnforcementModeChangedIntegrationEvent.For(
            "signature.requests_per_period",
            "Signature",
            mode,
            changedAtUtc
        );

    private static Task HandleAsync(
        InMemoryQuotaModes modes,
        QuotaEnforcementModeChangedIntegrationEvent notice,
        FakeUnitOfWork? unitOfWork = null
    ) =>
        QuotaEnforcementModeChangedConsumer.Handle(
            notice,
            modes,
            unitOfWork ?? new FakeUnitOfWork(),
            new FakeCorrelationContext(),
            CancellationToken.None
        );
}
