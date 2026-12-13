extern alias BbTesting;
using BbTesting::TaxVision.BuildingBlocks.Testing.Integration;
using BuildingBlocks.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using TaxVision.Auth.Domain.Terms;
using TaxVision.Auth.Domain.Users;
using TaxVision.Auth.Infrastructure.Persistence;
using TaxVision.Auth.Infrastructure.Persistence.Purge;

namespace TaxVision.Auth.Tests.Integration;

/// <summary>
/// CP-19 (D-41): la aceptación de los Términos sobrevive a la purga como prueba (versión, fecha y hash del texto). A los
/// 7 años del fin de la cuenta el job quita la IP y el navegador; empieza en simulación.
/// </summary>
public sealed class TermsAcceptanceRetentionJobTests : IAsyncLifetime
{
    private static readonly DateTime AcceptedAt = new(2026, 2, 1, 10, 0, 0, DateTimeKind.Utc);

    private readonly TemporaryTestDatabase _database = new(
        "auth_terms_ret",
        () =>
            Environment.GetEnvironmentVariable("AUTH_DB_CONNECTION")
            ?? new ConfigurationBuilder()
                .AddUserSecrets("c9f518b8-3374-4abd-a7b6-f0b20cb0877f")
                .Build()
                .GetConnectionString("Default")
            ?? throw new InvalidOperationException("Set AUTH_DB_CONNECTION or the Api user-secrets to run this test."),
        connection =>
        {
            using var db = new AuthDbContext(
                new DbContextOptionsBuilder<AuthDbContext>().UseSqlServer(connection).Options,
                new NoTenant()
            );
            db.Database.Migrate();
        }
    );

    private readonly Guid _expired = Guid.NewGuid();
    private readonly Guid _recent = Guid.NewGuid();
    private readonly Guid _active = Guid.NewGuid();

    public async Task InitializeAsync()
    {
        await using var db = NewContext();
        var staffTerms = TermsVersion
            .Publish(
                TermsKind.StaffTerms,
                "s-1",
                Guid.NewGuid(),
                new string('b', 64),
                PersonalTerms.Locale,
                Guid.NewGuid(),
                AcceptedAt
            )
            .Value;
        foreach (var tenant in new[] { _expired, _recent, _active })
        {
            db.UserTermsAcceptances.Add(
                UserTermsAcceptance
                    .Accept(
                        tenant,
                        Guid.NewGuid(),
                        UserActorType.TenantEmployee,
                        staffTerms,
                        new UserTermsEvidence("203.0.113.7", "Mozilla/5.0", "Chrome on Windows", Guid.NewGuid()),
                        AcceptedAt
                    )
                    .Value
            );
            db.TenantTermsAcceptances.Add(
                TenantTermsAcceptance.Accept(
                    tenant,
                    Guid.NewGuid(),
                    "2026-01",
                    Guid.NewGuid(),
                    new string('a', 64),
                    "Settings",
                    "203.0.113.7",
                    "Mozilla/5.0",
                    AcceptedAt
                )
            );
        }
        await db.SaveChangesAsync();
    }

    public Task DisposeAsync() => Task.CompletedTask;

    [Fact(Timeout = 120_000)]
    public async Task Purge_keeps_the_proof_and_the_job_drops_ip_and_browser_after_the_period()
    {
        await PurgeAsync(_expired);
        await PurgeAsync(_recent);
        Assert.NotNull((await RowAsync(_expired)).TenantPurgedAtUtc);
        Assert.Null((await RowAsync(_active)).TenantPurgedAtUtc);
        await using (var db = NewContext())
            await db
                .TenantTermsAcceptances.IgnoreQueryFilters()
                .Where(a => a.TenantId == _expired)
                .ExecuteUpdateAsync(s =>
                    s.SetProperty(a => a.TenantPurgedAtUtc, (DateTime?)DateTime.UtcNow.AddYears(-7).AddDays(-1))
                );
        await using (var db = NewContext())
            await db
                .UserTermsAcceptances.IgnoreQueryFilters()
                .Where(a => a.TenantId == _expired)
                .ExecuteUpdateAsync(s =>
                    s.SetProperty(a => a.TenantPurgedAtUtc, (DateTime?)DateTime.UtcNow.AddYears(-7).AddDays(-1))
                );
        var job = Job();

        var dryRun = await job.RunAsync(dryRun: true, CancellationToken.None);
        Assert.Equal(2, dryRun.ByTenant.GetValueOrDefault(_expired));
        Assert.Equal("203.0.113.7", (await PersonRowAsync(_expired)).AcceptedFromIp);
        Assert.Equal("203.0.113.7", (await RowAsync(_expired)).AcceptedFromIp);

        var real = await job.RunAsync(dryRun: false, CancellationToken.None);

        Assert.Equal(2, real.ByTenant.GetValueOrDefault(_expired));
        var expired = await RowAsync(_expired);
        Assert.Equal((null, null), (expired.AcceptedFromIp, expired.UserAgent));
        Assert.Equal(
            ("2026-01", AcceptedAt, new string('a', 64)),
            (expired.TermsVersion, expired.AcceptedAtUtc, expired.ContentHash)
        );
        Assert.Equal("203.0.113.7", (await RowAsync(_recent)).AcceptedFromIp);
        Assert.Equal("Mozilla/5.0", (await RowAsync(_active)).UserAgent);

        // F0-18: la prueba de cada persona sigue la misma regla.
        var person = await PersonRowAsync(_expired);
        Assert.Equal((null, null, null), (person.AcceptedFromIp, person.UserAgent, person.DeviceName));
        Assert.Equal(
            ("s-1", AcceptedAt, new string('b', 64)),
            (person.TermsVersion, person.AcceptedAtUtc, person.ContentHash)
        );
        Assert.Equal("Chrome on Windows", (await PersonRowAsync(_recent)).DeviceName);
        Assert.Null((await PersonRowAsync(_active)).TenantPurgedAtUtc);
    }

    /// <summary>F0-18: la base rechaza editar o borrar la prueba; sin purga tampoco deja quitarle la IP.</summary>
    [Theory(Timeout = 120_000)]
    [InlineData("UPDATE UserTermsAcceptances SET TermsVersion = 'x' WHERE TenantId = {0}")]
    [InlineData("UPDATE UserTermsAcceptances SET AcceptedAtUtc = SYSUTCDATETIME() WHERE TenantId = {0}")]
    [InlineData("UPDATE UserTermsAcceptances SET IpAddress = NULL WHERE TenantId = {0}")]
    [InlineData(
        "UPDATE UserTermsAcceptances SET IpAddress = '1.1.1.1', TenantPurgedAtUtc = SYSUTCDATETIME() WHERE TenantId = {0}"
    )]
    [InlineData("DELETE FROM UserTermsAcceptances WHERE TenantId = {0}")]
    public async Task A_personal_acceptance_is_never_edited_nor_deleted(string sql)
    {
        await using (var db = NewContext())
            await Assert.ThrowsAsync<Microsoft.Data.SqlClient.SqlException>(() =>
                db.Database.ExecuteSqlRawAsync(sql, _active)
            );

        var row = await PersonRowAsync(_active);
        Assert.Equal(("s-1", AcceptedAt, "203.0.113.7"), (row.TermsVersion, row.AcceptedAtUtc, row.AcceptedFromIp));
    }

    private async Task PurgeAsync(Guid tenant)
    {
        await using var db = NewContext();
        await new AuthTenantPurgeParticipant(db).PurgeAsync(tenant, CancellationToken.None);
        await db.SaveChangesAsync();
    }

    private async Task<TenantTermsAcceptance> RowAsync(Guid tenant)
    {
        await using var db = NewContext();
        return await db
            .TenantTermsAcceptances.IgnoreQueryFilters()
            .AsNoTracking()
            .SingleAsync(a => a.TenantId == tenant);
    }

    private async Task<UserTermsAcceptance> PersonRowAsync(Guid tenant)
    {
        await using var db = NewContext();
        return await db.UserTermsAcceptances.IgnoreQueryFilters().AsNoTracking().SingleAsync(a => a.TenantId == tenant);
    }

    private TermsAcceptanceRetentionJob Job()
    {
        var services = new ServiceCollection();
        services.AddScoped<AuthDbContext>(_ => NewContext());
        services.Configure<TermsAcceptanceRetentionOptions>(_ => { });
        var provider = services.BuildServiceProvider();
        return new TermsAcceptanceRetentionJob(
            provider.GetRequiredService<IServiceScopeFactory>(),
            provider.GetRequiredService<IOptionsMonitor<TermsAcceptanceRetentionOptions>>(),
            NullLogger<TermsAcceptanceRetentionJob>.Instance
        );
    }

    private AuthDbContext NewContext() =>
        new(
            new DbContextOptionsBuilder<AuthDbContext>().UseSqlServer(_database.ConnectionString).Options,
            new NoTenant()
        );

    private sealed class NoTenant : ITenantContext
    {
        public Guid TenantId => Guid.Empty;
        public bool HasTenant => false;

        public void SetTenant(Guid id) { }
    }
}
