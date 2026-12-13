using BuildingBlocks.Tenancy;
using Microsoft.EntityFrameworkCore;
using TaxVision.Connectors.Application.Platform;
using TaxVision.Connectors.Domain.Accounts;
using TaxVision.Connectors.Domain.Shared;
using TaxVision.Connectors.Infrastructure.Persistence;
using TaxVision.Connectors.Infrastructure.Persistence.Queries;

namespace TaxVision.Connectors.Tests.Integration;

/// <summary>Cuentas conectadas y su historial contra SQL real: entre oficinas, con filtros y la dirección enmascarada.</summary>
[Collection(ConnectorsJobHost.Collection)]
public sealed class ConnectedMailboxesReaderIntegrationTests
{
    private static readonly DateTime Start = new(2026, 12, 1, 12, 0, 0, DateTimeKind.Utc);
    private readonly Guid _tenantId = Guid.NewGuid();
    private readonly Guid _admin = Guid.NewGuid();
    private readonly Guid _employee = Guid.NewGuid();

    [Fact(Timeout = 120_000)]
    public async Task The_history_is_saved_with_every_change_and_never_shows_the_address()
    {
        var accountId = await SeedAsync("maria@example.test", _employee);
        await ChangeAsync(accountId, account => account.Disconnect(Start.AddDays(1), _employee));
        await ChangeAsync(accountId, account => account.MarkConnected(Start.AddDays(2), _employee));
        await ChangeAsync(accountId, account => account.MarkError(Rejected, Start.AddDays(3)));

        await using var db = NewContext();
        var reader = new ConnectedMailboxesReader(db);
        var listed = await reader.ListAsync(Filter(), 1, 25, default);
        var history = await reader.FindHistoryAsync(accountId, 50, default);

        var item = Assert.Single(listed.Items);
        Assert.Equal("m***@example.test", item.MaskedAddress);
        Assert.Equal(
            ("NeedsAttention", "ProviderRejected", false),
            (item.Situation, item.AttentionReason, item.IsOffice)
        );
        Assert.Equal(4, item.ChangeCount);
        Assert.Equal(
            ["ConnectionLost", "Reconnected", "Disconnected", "Connected"],
            history!.Entries.Select(entry => entry.Event)
        );
        Assert.Equal([null, _employee, _employee, _admin], history.Entries.Select(entry => entry.ActorUserId));
        Assert.DoesNotContain("maria", System.Text.Json.JsonSerializer.Serialize(new { listed, history }));
    }

    [Fact(Timeout = 120_000)]
    public async Task Filters_by_owner_situation_and_dates_without_losing_the_totals()
    {
        var office = await SeedAsync("office@example.test", null);
        var personal = await SeedAsync("luis@example.test", _employee);
        await ChangeAsync(personal, account => account.Disconnect(Start.AddDays(5), _employee));

        await using var db = NewContext();
        var reader = new ConnectedMailboxesReader(db);
        var officeOwned = await reader.ListAsync(Filter() with { OfficeOwned = true }, 1, 25, default);
        var disconnected = await reader.ListAsync(
            Filter() with
            {
                Situation = ConnectedMailboxSituation.Disconnected,
            },
            1,
            25,
            default
        );
        var changedLater = await reader.ListAsync(Filter() with { ChangedFromUtc = Start.AddDays(4) }, 1, 25, default);

        Assert.Equal(office, Assert.Single(officeOwned.Items).AccountId);
        Assert.Equal(personal, Assert.Single(disconnected.Items).AccountId);
        Assert.Equal(new ConnectedMailboxTotals(1, 0, 1), disconnected.Totals);
        Assert.Equal(1, disconnected.Total);
        Assert.Equal(personal, Assert.Single(changedLater.Items).AccountId);
    }

    [Fact(Timeout = 120_000)]
    public async Task An_unknown_account_has_no_history()
    {
        await using var db = NewContext();
        Assert.Null(await new ConnectedMailboxesReader(db).FindHistoryAsync(Guid.NewGuid(), 50, default));
    }

    private static TenantEmailAccountErrorCause Rejected { get; } =
        new(TenantEmailAccountErrorSource.OAuthRefresh, "invalid_grant", "maria must not travel", "corr");

    private ConnectedMailboxFilter Filter() => new(_tenantId, null, null, null, null, null);

    private async Task<Guid> SeedAsync(string address, Guid? owner)
    {
        await using var db = NewContext();
        var account = TenantEmailAccount
            .Create(_tenantId, address, ProviderCode.Gmail, _admin, Start, null, owner)
            .Value;
        account.MarkConnected(Start, _admin);
        account.Activate(Start);
        db.TenantEmailAccounts.Add(account);
        await db.SaveChangesAsync();
        return account.Id;
    }

    private static async Task ChangeAsync(Guid accountId, Action<TenantEmailAccount> change)
    {
        await using var db = NewContext();
        change(await db.TenantEmailAccounts.IgnoreQueryFilters().SingleAsync(account => account.Id == accountId));
        await db.SaveChangesAsync();
    }

    private static ConnectorsDbContext NewContext() =>
        new(
            new DbContextOptionsBuilder<ConnectorsDbContext>()
                .UseSqlServer(ConnectorsIntegrationDatabase.ConnectionString)
                .Options,
            new NoTenant()
        );

    private sealed class NoTenant : ITenantContext
    {
        public Guid TenantId => Guid.Empty;
        public bool HasTenant => false;

        public void SetTenant(Guid id) { }
    }
}
