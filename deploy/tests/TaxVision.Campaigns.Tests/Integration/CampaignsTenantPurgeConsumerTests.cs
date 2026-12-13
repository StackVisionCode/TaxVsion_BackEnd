extern alias BbTesting;

using BbTesting::TaxVision.BuildingBlocks.Testing.Integration;
using BuildingBlocks.Messaging.TenantIntegrationEvents;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using TaxVision.Campaigns.Application.Purge;
using TaxVision.Campaigns.Domain.Campaigns;
using TaxVision.Campaigns.Domain.Consent;
using TaxVision.Campaigns.Domain.Unsubscribes;
using TaxVision.Campaigns.Infrastructure.Persistence;
using TaxVision.Campaigns.Infrastructure.Purge;
using Xunit;

namespace TaxVision.Campaigns.Tests.Integration;

/// <summary>
/// V2-F5-L11: la purga borra todo lo de la oficina en Campaigns y deja intacta a la otra. Las bajas de correo
/// (<c>EmailUnsubscribes</c>) quedan: registro legal, decisión del dueño. D-79: de las pruebas de consentimiento
/// (<c>MarketingConsents</c>) queda solo la prueba.
/// </summary>
public sealed class CampaignsTenantPurgeConsumerTests : IAsyncLifetime
{
    private static readonly Guid Target = Guid.NewGuid();
    private static readonly Guid Other = Guid.NewGuid();
    private static readonly IReadOnlySet<string> Kept = new HashSet<string>
    {
        "EmailUnsubscribes",
        "MarketingConsents",
    };
    private MigrationTestDatabase _database = null!;

    public async Task InitializeAsync()
    {
        _database = new MigrationTestDatabase(CampaignsTestDatabase.ServerConnectionString, "cmppurge");
        await using var db = NewContext();
        await db.Database.MigrateAsync();
    }

    public async Task DisposeAsync() => await _database.DisposeAsync();

    [Fact]
    public async Task Deletes_only_the_target_tenant()
    {
        var rows = await SeedAsync();
        var run = Guid.NewGuid();

        var ack = await PurgeAsync(run, attempt: 1);

        Assert.NotNull(ack);
        Assert.Equal("Campaigns", ack.Service);
        Assert.Equal(Target, ack.PurgedTenantId);
        Assert.Equal(run, ack.PurgeRunId);
        Assert.Equal([TenantPurgeLegalExceptions.LegalRecords], ack.RetainedLegalExceptions);
        Assert.Equal(0, ack.DeletedFiles);
        var targetRows = rows.Where(r => r.TenantId == Target).ToList();
        Assert.Equal(targetRows.Count(r => !Kept.Contains(r.Table)), ack.DeletedRecords);
        Assert.Empty(await TenantRowsSeeder.PurgeProblemsAsync(_database.ConnectionString, rows, Target, Kept));
        await using var db = NewContext();
        var purgedTables = CampaignsTenantPurge
            .PurgedEntities.Select(t => db.Model.FindEntityType(t)!.GetTableName()!)
            .ToHashSet();
        Assert.Equal(
            purgedTables.Order(),
            targetRows.Select(r => r.Table).Where(t => !Kept.Contains(t)).Distinct().Order()
        );
    }

    // Registro legal de bajas (CAN-SPAM): la baja de la oficina no se borra.
    [Fact]
    public async Task Email_unsubscribes_are_kept()
    {
        var rows = await SeedAsync();

        await PurgeAsync(Guid.NewGuid(), attempt: 1);

        var unsubscribe = Assert.Single(rows, r => r.Table == "EmailUnsubscribes" && r.TenantId == Target);
        Assert.True(await TenantRowsSeeder.ExistsAsync(_database.ConnectionString, unsubscribe));
    }

    // CA-23: de la baja queda solo la prueba (destino y fecha), sin token ni cliente; quien nunca se dio de baja se borra.
    [Fact]
    public async Task Email_unsubscribes_keep_only_the_proof_of_opt_out()
    {
        var at = new DateTime(2026, 5, 1, 9, 0, 0, DateTimeKind.Utc);
        var optedOut = EmailUnsubscribe.Issue(Target, "gone@example.com", Guid.NewGuid(), at).Value;
        optedOut.IssueToken(at);
        optedOut.Unsubscribe(at.AddDays(2), EmailUnsubscribeSource.OneClick);
        var subscribed = EmailUnsubscribe.Issue(Target, "still@example.com", Guid.NewGuid(), at).Value;
        subscribed.IssueToken(at);
        await using (var seed = NewContext())
        {
            seed.EmailUnsubscribes.AddRange(optedOut, subscribed);
            await seed.SaveChangesAsync();
        }

        await PurgeAsync(Guid.NewGuid(), attempt: 1);

        await using var db = NewContext();
        var left = await db
            .EmailUnsubscribes.IgnoreQueryFilters()
            .Where(u => u.TenantId == Target)
            .Select(u => u.Id)
            .ToListAsync();
        Assert.Equal([optedOut.Id], left);
        var kept = await db
            .EmailUnsubscribes.IgnoreQueryFilters()
            .AsNoTracking()
            .Include(u => u.Tokens)
            .SingleAsync(u => u.Id == optedOut.Id);
        Assert.Equal(
            ("gone@example.com", at.AddDays(2), (EmailUnsubscribeSource?)EmailUnsubscribeSource.OneClick),
            (kept.Email, kept.UnsubscribedAtUtc!.Value, kept.Source)
        );
        Assert.Null(kept.CustomerId);
        Assert.Empty(kept.Tokens);
    }

    // D-79: queda destino, canal, fecha, fuente y texto; sin contacto, evidencia ni quién la registró.
    [Fact]
    public async Task Marketing_consents_keep_only_the_proof()
    {
        var captured = new DateTime(2026, 3, 1, 15, 0, 0, DateTimeKind.Utc);
        var consent = MarketingConsent
            .Record(
                Target,
                CampaignChannel.Sms,
                "+13055550100",
                Guid.NewGuid(),
                new ConsentProof(ConsentSource.WebForm, "I agree to receive texts.", "Signed by Jane Doe"),
                Guid.NewGuid(),
                captured
            )
            .Value;
        await using (var seed = NewContext())
        {
            seed.MarketingConsents.Add(consent);
            await seed.SaveChangesAsync();
        }

        await PurgeAsync(Guid.NewGuid(), attempt: 1);

        await using var db = NewContext();
        var kept = await db.MarketingConsents.IgnoreQueryFilters().AsNoTracking().SingleAsync(c => c.Id == consent.Id);
        Assert.Equal(
            (CampaignChannel.Sms, "+13055550100", ConsentSource.WebForm, "I agree to receive texts.", captured),
            (kept.Channel, kept.Destination, kept.Source, kept.DisclosureText, kept.CapturedAtUtc)
        );
        Assert.Null(kept.ContactId);
        Assert.Null(kept.Evidence);
        Assert.Equal(Guid.Empty, kept.CapturedByUserId);
        Assert.NotNull(kept.TenantPurgedAtUtc);
    }

    [Fact]
    public async Task Second_request_is_harmless()
    {
        var rows = await SeedAsync();
        var run = Guid.NewGuid();

        var first = await PurgeAsync(run, attempt: 1);
        var second = await PurgeAsync(run, attempt: 2);

        Assert.True(first!.DeletedRecords > 0);
        Assert.NotNull(second);
        Assert.Equal(run, second.PurgeRunId);
        Assert.Equal(0, second.DeletedRecords);
        Assert.Empty(await TenantRowsSeeder.PurgeProblemsAsync(_database.ConnectionString, rows, Target, Kept));
    }

    private CampaignsDbContext NewContext() =>
        new(
            new DbContextOptionsBuilder<CampaignsDbContext>().UseSqlServer(_database.ConnectionString).Options,
            new CampaignsTestDatabase.FixedTenant(Guid.Empty)
        );

    // La fila sembrada de EmailUnsubscribes es una baja dada: es la que la purga conserva.
    private Task<IReadOnlyList<SeededRow>> SeedAsync() =>
        TenantRowsSeeder.SeedAsync(
            _database.ConnectionString,
            [Target, Other],
            (table, column, _) =>
                table == "EmailUnsubscribes" && column == "UnsubscribedAtUtc"
                    ? new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc)
                    : TenantRowsSeeder.Default
        );

    private async Task<TenantPurgeStepCompletedIntegrationEvent?> PurgeAsync(Guid run, int attempt)
    {
        await using var db = NewContext();
        var request = new TenantPurgeRequestedIntegrationEvent
        {
            TenantId = Target,
            PurgedTenantId = Target,
            PurgeRunId = run,
            Attempt = attempt,
            ClosedAtUtc = DateTime.UtcNow.AddDays(-400),
            RequestedAtUtc = DateTime.UtcNow,
        };
        return await TenantPurgeRequestedConsumer.Handle(
            request,
            new CampaignsTenantPurge(db),
            db,
            TimeProvider.System,
            NullLogger<TenantPurgeRequestedIntegrationEvent>.Instance,
            CancellationToken.None
        );
    }
}
