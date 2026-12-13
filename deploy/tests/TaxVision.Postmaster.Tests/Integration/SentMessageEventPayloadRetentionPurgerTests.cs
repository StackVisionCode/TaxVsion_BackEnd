using Microsoft.EntityFrameworkCore;
using TaxVision.Postmaster.Infrastructure.Retention;

namespace TaxVision.Postmaster.Tests.Integration;

// F2-03 (CA-10, CA-14, D-41): a los 90 días el evento del proveedor pierde su cuerpo crudo; queda tipo, fecha y motivo.
[Collection(PostmasterTemporaryDatabase.Collection)]
public sealed class SentMessageEventPayloadRetentionPurgerTests : IAsyncLifetime
{
    private readonly PostmasterTemporaryDatabase _database = new("pmspayload");

    public Task InitializeAsync() => _database.CreateAsync();

    public async Task DisposeAsync() => await _database.DisposeAsync();

    [Fact(Timeout = 120_000)]
    public async Task Provider_payloads_older_than_the_cutoff_are_cleared()
    {
        var now = DateTime.UtcNow;
        var old = await _database.SeedSentAsync(now.AddDays(-100), "ana@example.com");
        var recent = await _database.SeedSentAsync(now.AddDays(-10), "bob@example.com");
        await using (var seed = _database.NewContext())
        {
            await Backdate(seed, old.Id, now.AddDays(-100));
            await Backdate(seed, recent.Id, now.AddDays(-10));
        }

        int cleared;
        await using (var db = _database.NewContext())
            cleared = await new SentMessageEventPayloadRetentionPurger(db).ClearAsync(
                now.AddDays(-90),
                batchSize: 1,
                CancellationToken.None
            );

        Assert.True(cleared >= 1);
        await using var verify = _database.NewContext();
        var events = await verify.SentMessageEvents.IgnoreQueryFilters().AsNoTracking().ToListAsync();
        Assert.All(events.Where(e => e.SentMessageId == old.Id), e => Assert.Null(e.RawPayload));
        Assert.All(events.Where(e => e.SentMessageId == recent.Id), e => Assert.NotNull(e.RawPayload));
        Assert.NotEmpty(events.Where(e => e.SentMessageId == old.Id));
    }

    private static Task<int> Backdate(
        TaxVision.Postmaster.Infrastructure.Persistence.PostmasterDbContext db,
        Guid id,
        DateTime at
    ) =>
        db
            .SentMessageEvents.IgnoreQueryFilters()
            .Where(e => e.SentMessageId == id)
            .ExecuteUpdateAsync(s =>
                s.SetProperty(e => e.EventAtUtc, at).SetProperty(e => e.RawPayload, "{\"otp\":\"123456\"}")
            );
}
