using BuildingBlocks.Quotas;
using Microsoft.Extensions.DependencyInjection;
using TaxVision.Connectors.Application.Abstractions;
using TaxVision.Connectors.Application.Accounts;
using TaxVision.Connectors.Domain.Accounts;
using TaxVision.Connectors.Domain.RateLimiting;
using TaxVision.Connectors.Tests.Accounts;

namespace TaxVision.Connectors.Tests.Integration;

/// <summary>COM-011 contra SQL Server: el libro real en la base de Connectors y el tope leído de la proyección local.</summary>
[Collection(ConnectorsJobHost.Collection)]
public sealed class MailboxCapacityIntegrationTests : IAsyncLifetime
{
    private readonly ConnectorsJobHost _host = new("conmbx");
    private readonly Guid _tenant = Guid.NewGuid();

    public async Task InitializeAsync()
    {
        await _host.StartAsync(services =>
            services.AddSingleton<IMailboxQuotaModeReader>(new FixedMailboxQuotaMode(MailboxCapacityMode.Enforce))
        );
        await using var db = _host.NewContext();
        var projection = TenantPlanCodeProjection.Create(_tenant, "enterprise", 1);
        projection.ApplyEntitlementValues(1, new Dictionary<string, string> { [MailboxCapacity.Key] = "1" });
        db.TenantPlanCodeProjections.Add(projection);
        await db.SaveChangesAsync();
    }

    public async Task DisposeAsync() => await _host.DisposeAsync();

    [Fact(Timeout = 120_000)]
    public async Task Two_mailboxes_racing_for_the_last_unit_never_both_get_it()
    {
        var outcomes = await Task.WhenAll(ReserveAsync(Guid.NewGuid()), ReserveAsync(Guid.NewGuid()));

        Assert.Single(outcomes, r => r.IsSuccess);
        Assert.Single(outcomes, r => r.IsFailure && r.Error.Code == MailboxCapacity.LimitReachedCode);
    }

    [Fact(Timeout = 120_000)]
    public async Task Disconnecting_and_reconnecting_the_same_mailbox_consumes_again_and_reauthorizing_does_not()
    {
        var account = Guid.NewGuid();
        await ConnectAsync(account);

        Assert.Null((await ReserveAsync(account)).Value);
        Assert.Equal(1, await UsedAsync());

        await InScopeAsync(
            (capacity, unit) =>
                unit.RunAsync(
                    async (outbox, ct) =>
                    {
                        await capacity.ReleaseAsync(_tenant, account, outbox, ct);
                        return true;
                    }
                )
        );
        Assert.Equal(0, await UsedAsync());

        await ConnectAsync(account);
        Assert.Equal(1, await UsedAsync());
        Assert.True((await ReserveAsync(Guid.NewGuid())).IsFailure);
        Assert.True(await _host.WaitForOutgoingAsync("usage_summary_changed") >= 3);
    }

    private async Task ConnectAsync(Guid account)
    {
        var reserved = await ReserveAsync(account);
        Assert.NotNull(reserved.Value);
        await InScopeAsync(
            (capacity, unit) =>
                unit.RunAsync(
                    async (outbox, ct) =>
                    {
                        await capacity.ConfirmAsync(reserved.Value, outbox, ct);
                        return true;
                    }
                )
        );
    }

    private async Task<BuildingBlocks.Results.Result<MailboxCapacityUnit?>> ReserveAsync(Guid account)
    {
        await using var scope = _host.Services.CreateAsyncScope();
        return await scope
            .ServiceProvider.GetRequiredService<MailboxCapacity>()
            .ReserveAsync(_tenant, account, CancellationToken.None);
    }

    private async Task InScopeAsync(Func<MailboxCapacity, IOutboxUnit, Task> work)
    {
        await using var scope = _host.Services.CreateAsyncScope();
        await work(
            scope.ServiceProvider.GetRequiredService<MailboxCapacity>(),
            scope.ServiceProvider.GetRequiredService<IOutboxUnit>()
        );
    }

    private async Task<long> UsedAsync()
    {
        await using var scope = _host.Services.CreateAsyncScope();
        var usage = await scope
            .ServiceProvider.GetRequiredService<IQuotaLedger>()
            .GetUsageAsync(_tenant, MailboxCapacity.Key, UsagePeriod.OngoingKey);
        return usage.Used;
    }
}
