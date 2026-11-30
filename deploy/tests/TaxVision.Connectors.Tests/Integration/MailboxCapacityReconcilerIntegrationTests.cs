using BuildingBlocks.Quotas;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using TaxVision.Connectors.Application.Abstractions;
using TaxVision.Connectors.Application.Accounts;
using TaxVision.Connectors.Domain.Accounts;
using TaxVision.Connectors.Domain.Shared;
using TaxVision.Connectors.Tests.Accounts;

namespace TaxVision.Connectors.Tests.Integration;

/// <summary>
/// COM-011, conciliación diaria contra SQL Server: los buzones vivos de cada oficina frente a lo usado en el libro.
/// Un buzón vivo sin unidad la recibe ya usada; la unidad de un buzón desconectado se libera; nunca se desconecta un
/// buzón, aunque quede por encima del tope.
/// </summary>
[Collection(ConnectorsJobHost.Collection)]
public sealed class MailboxCapacityReconcilerIntegrationTests : IAsyncLifetime
{
    private static readonly DateTime Now = new(2026, 11, 30, 12, 0, 0, DateTimeKind.Utc);

    private readonly ConnectorsJobHost _host = new("conrec");
    private readonly Guid _tenant = Guid.NewGuid();

    public async Task InitializeAsync() =>
        await _host.StartAsync(services =>
            services.AddSingleton<IMailboxQuotaModeReader>(new FixedMailboxQuotaMode(MailboxCapacityMode.Enforce))
        );

    public async Task DisposeAsync() => await _host.DisposeAsync();

    [Fact(Timeout = 120_000)]
    public async Task The_ledger_ends_up_counting_exactly_the_live_mailboxes_and_no_mailbox_is_disconnected()
    {
        var counted = await AddAccountAsync("counted@office.test");
        var uncounted = await AddAccountAsync("uncounted@office.test", reserve: false);
        var gone = await AddAccountAsync("gone@office.test");
        await DisconnectWithoutReleasingAsync(gone);
        Assert.Equal(2, await UsedAsync());

        var corrected = await ReconcileAsync();

        Assert.Equal(1, corrected);
        Assert.Equal(2, await UsedAsync());
        Assert.Equal(QuotaReservationStatus.Committed, await LiveStatusAsync(counted));
        Assert.Equal(QuotaReservationStatus.Committed, await LiveStatusAsync(uncounted));
        Assert.Null(await LiveStatusAsync(gone));
        Assert.Equal(
            [TenantEmailAccountStatus.Active, TenantEmailAccountStatus.Active],
            await StatusesAsync(counted, uncounted)
        );
        Assert.True(await _host.WaitForOutgoingAsync("usage_summary_changed") >= 1);
    }

    [Fact(Timeout = 120_000)]
    public async Task A_second_pass_finds_nothing_to_correct()
    {
        await AddAccountAsync("one@office.test", reserve: false);
        await ReconcileAsync();
        var used = await UsedAsync();

        var corrected = await ReconcileAsync();

        Assert.Equal(0, corrected);
        Assert.Equal(used, await UsedAsync());
    }

    private async Task<Guid> AddAccountAsync(string email, bool reserve = true)
    {
        var account = TenantEmailAccount.Create(_tenant, email, ProviderCode.Imap, Guid.NewGuid(), Now).Value;
        account.MarkConnected(Now);
        account.Activate(Now);
        await using (var db = _host.NewContext())
        {
            db.TenantEmailAccounts.Add(account);
            await db.SaveChangesAsync();
        }

        if (reserve)
            await InScopeAsync(
                async (capacity, unit) =>
                {
                    var reserved = await capacity.ReserveAsync(_tenant, account.Id, CancellationToken.None);
                    await unit.RunAsync(
                        async (outbox, ct) =>
                        {
                            await capacity.ConfirmAsync(reserved.Value, outbox, ct);
                            return true;
                        }
                    );
                }
            );
        return account.Id;
    }

    // Un camino que desconecta sin pasar por el libro: la unidad queda contando.
    private async Task DisconnectWithoutReleasingAsync(Guid accountId)
    {
        await using var db = _host.NewContext();
        var account = await db.TenantEmailAccounts.IgnoreQueryFilters().SingleAsync(a => a.Id == accountId);
        account.Disconnect(Now);
        await db.SaveChangesAsync();
    }

    private async Task<int> ReconcileAsync()
    {
        await using var scope = _host.Services.CreateAsyncScope();
        return await scope
            .ServiceProvider.GetRequiredService<MailboxCapacityReconciler>()
            .ReconcileAsync(CancellationToken.None);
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

    private async Task<QuotaReservationStatus?> LiveStatusAsync(Guid accountId)
    {
        await using var scope = _host.Services.CreateAsyncScope();
        var history = await scope
            .ServiceProvider.GetRequiredService<IMailboxCapacityUnits>()
            .GetAsync(_tenant, accountId, CancellationToken.None);
        return history.LiveStatus;
    }

    private async Task<TenantEmailAccountStatus[]> StatusesAsync(params Guid[] ids)
    {
        await using var db = _host.NewContext();
        return await db
            .TenantEmailAccounts.IgnoreQueryFilters()
            .Where(a => ids.Contains(a.Id))
            .Select(a => a.Status)
            .ToArrayAsync();
    }
}
