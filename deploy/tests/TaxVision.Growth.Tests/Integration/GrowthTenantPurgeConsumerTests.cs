extern alias BbTesting;

using BbTesting::TaxVision.BuildingBlocks.Testing.Integration;
using BuildingBlocks.Messaging.TenantIntegrationEvents;
using BuildingBlocks.Tenancy;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using TaxVision.Growth.Infrastructure.Persistence;
using TaxVision.Growth.Infrastructure.Purge;
using Xunit;

namespace TaxVision.Growth.Tests.Integration;

/// <summary>
/// V2-F5-L11: la purga borra lo de la oficina en Codes y Referrals y deja intacta a la otra. En un referido entre
/// oficinas, lo que el registro de la otra oficina todavía referencia (FK) se queda.
/// </summary>
public sealed class GrowthTenantPurgeConsumerTests : IAsyncLifetime
{
    private static readonly Guid Target = Guid.NewGuid();
    private static readonly Guid Other = Guid.NewGuid();

    // Auditoría de la oficina: se conserva (decisión del dueño).
    private static readonly IReadOnlySet<string> AuditKept = new HashSet<string> { "audit.AuditEntries" };
    private MigrationTestDatabase _database = null!;

    public async Task InitializeAsync()
    {
        _database = new MigrationTestDatabase(ServerConnectionString, "grwpurge");
        await using var db = NewContext();
        await db.Database.MigrateAsync();
    }

    public async Task DisposeAsync() => await _database.DisposeAsync();

    [Fact]
    public async Task Deletes_only_the_target_tenant()
    {
        var rows = await SeedAsync(Target, Other);
        var run = Guid.NewGuid();

        var ack = await PurgeAsync(run, attempt: 1);

        Assert.NotNull(ack);
        Assert.Equal("Growth", ack.Service);
        Assert.Equal(Target, ack.PurgedTenantId);
        Assert.Equal(run, ack.PurgeRunId);
        Assert.Equal([TenantPurgeLegalExceptions.OfficeAuditRecords], ack.RetainedLegalExceptions);
        Assert.Equal(0, ack.DeletedFiles);
        var targetRows = rows.Where(r => r.TenantId == Target && !AuditKept.Contains(r.Table)).ToList();
        Assert.Equal(targetRows.Count, ack.DeletedRecords);
        Assert.Empty(await TenantRowsSeeder.PurgeProblemsAsync(_database.ConnectionString, rows, Target, AuditKept));
        await using var db = NewContext();
        var purgedTables = GrowthTenantPurge
            .PurgedEntities.Select(t => db.Model.FindEntityType(t)!.GetSchemaQualifiedTableName()!)
            .ToHashSet();
        Assert.Equal(purgedTables.Order(), targetRows.Select(r => r.Table).Distinct().Order());
    }

    [Fact]
    public async Task Second_request_is_harmless()
    {
        var rows = await SeedAsync(Target, Other);
        var run = Guid.NewGuid();

        var first = await PurgeAsync(run, attempt: 1);
        var second = await PurgeAsync(run, attempt: 2);

        Assert.True(first!.DeletedRecords > 0);
        Assert.NotNull(second);
        Assert.Equal(run, second.PurgeRunId);
        Assert.Equal(0, second.DeletedRecords);
        Assert.Empty(await TenantRowsSeeder.PurgeProblemsAsync(_database.ConnectionString, rows, Target, AuditKept));
    }

    // La oficina purgada refirió a otra: el alta de la otra sigue apuntando al código (y su programa) del referidor.
    [Fact]
    public async Task Keeps_the_referrer_code_another_office_signed_up_with()
    {
        var rows = await SeedAsync(Target, Other);
        var targetCode = Row(rows, "referrals.ReferralCodes", Target);
        await ExecuteAsync(
            "UPDATE referrals.ReferralAttributions SET ReferralCodeId = @code WHERE TenantId = @other",
            ("@code", targetCode.Key["Id"]),
            ("@other", Other)
        );

        await PurgeAsync(Guid.NewGuid(), attempt: 1);

        var kept = new HashSet<string>
        {
            "referrals.ReferralCodes",
            "referrals.ReferralPrograms",
            "audit.AuditEntries",
        };
        Assert.Empty(await TenantRowsSeeder.PurgeProblemsAsync(_database.ConnectionString, rows, Target, kept));
    }

    // La oficina purgada fue referida: el premio del referidor sigue apuntando a su alta y su calificación.
    [Fact]
    public async Task Keeps_the_referee_attribution_the_referrer_was_rewarded_for()
    {
        var rows = await SeedAsync(Target, Other);
        await ExecuteAsync(
            "UPDATE referrals.ReferralRewardCases SET AttributionId = a.Id, QualificationId = q.Id "
                + "FROM referrals.ReferralAttributions a, referrals.ReferralQualifications q "
                + "WHERE a.TenantId = @target AND q.TenantId = @target AND ReferralRewardCases.TenantId = @other",
            ("@target", Target),
            ("@other", Other)
        );

        await PurgeAsync(Guid.NewGuid(), attempt: 1);

        // Con la atribución quedan lo que ella referencia: su código y su programa.
        var kept = new HashSet<string>
        {
            "referrals.ReferralAttributions",
            "referrals.ReferralQualifications",
            "referrals.ReferralCodes",
            "referrals.ReferralPrograms",
            "audit.AuditEntries",
        };
        Assert.Empty(await TenantRowsSeeder.PurgeProblemsAsync(_database.ConnectionString, rows, Target, kept));
    }

    // Antes de tener oficina, el alta del referido usa su id de onboarding: esas filas también son de la oficina.
    [Fact]
    public async Task Purges_the_rows_kept_under_the_onboarding_id()
    {
        var onboarding = Guid.NewGuid();
        var rows = await SeedAsync(Target, Other, onboarding);
        await ExecuteAsync(
            "UPDATE referrals.ReferralAttributions SET RefereeId = @onboarding, RefereeTenantId = @target "
                + "WHERE TenantId = @onboarding",
            ("@target", Target),
            ("@onboarding", onboarding)
        );

        var ack = await PurgeAsync(Guid.NewGuid(), attempt: 1);

        var asTarget = rows.Select(r => r.TenantId == onboarding ? r with { TenantId = Target } : r).ToList();
        Assert.Equal(asTarget.Count(r => r.TenantId == Target && !AuditKept.Contains(r.Table)), ack!.DeletedRecords);
        Assert.Empty(
            await TenantRowsSeeder.PurgeProblemsAsync(_database.ConnectionString, asTarget, Target, AuditKept)
        );
    }

    private static SeededRow Row(IEnumerable<SeededRow> rows, string table, Guid tenant) =>
        Assert.Single(rows, r => r.Table == table && r.TenantId == tenant);

    private static string ServerConnectionString =>
        Environment.GetEnvironmentVariable("GROWTH_DB_CONNECTION")
        ?? new ConfigurationBuilder()
            .AddUserSecrets("799f9d80-8d1c-47d2-925d-taxvision-growth")
            .Build()
            .GetConnectionString("Default")
        ?? throw new InvalidOperationException("Set GROWTH_DB_CONNECTION or the Growth user-secrets.");

    private GrowthDbContext NewContext() =>
        new(
            new DbContextOptionsBuilder<GrowthDbContext>().UseSqlServer(_database.ConnectionString).Options,
            new FixedTenant(Target)
        );

    private Task<IReadOnlyList<SeededRow>> SeedAsync(params Guid[] tenants) =>
        TenantRowsSeeder.SeedAsync(_database.ConnectionString, tenants, ValidValue);

    // Valores que cumplen los CHECK de Growth; el resto lo genera el sembrador.
    private static object? ValidValue(string table, string column, Guid? tenant) =>
        (table, column) switch
        {
            ("codes.CodeQuotes" or "codes.CodeReservations" or "codes.CodeRedemptions", "GrossAmountCents") => 100L,
            ("codes.CodeQuotes" or "codes.CodeReservations" or "codes.CodeRedemptions", "DiscountAmountCents") => 0L,
            ("codes.CodeQuotes" or "codes.CodeReservations" or "codes.CodeRedemptions", "NetAmountCents") => 100L,
            ("codes.CodeUsageCounters", "MaxRedemptions") => 10,
            ("codes.CodeUsageCounters", "ActiveReservations" or "CommittedRedemptions") => 0,
            ("referrals.ReferralPrograms", "FlowType") => "TaxpayerToTaxpayer",
            ("referrals.ReferralPrograms", "ScopeType") => "Tenant",
            ("referrals.ReferralPrograms", "TenantScopeId") => tenant ?? Guid.NewGuid(),
            ("referrals.ReferralPrograms", "RewardBasisPoints") => 100,
            ("referrals.ReferrerBenefits", "AppliedBasisPoints") => 100,
            ("referrals.ReferralRewardQuotaCounters", "Maximum") => 10,
            ("referrals.ReferralRewardQuotaCounters", "ReservedCount") => 0,
            ("referrals.ReferralRewardQuotaCounters" or "referrals.ReferralRewardQuotaReservations", "CalendarYear") =>
                2026,
            _ => null,
        };

    private async Task ExecuteAsync(string sql, params (string Name, object Value)[] parameters)
    {
        await using var connection = new SqlConnection(_database.ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
            command.Parameters.AddWithValue(name, value);
        Assert.True(await command.ExecuteNonQueryAsync() > 0, sql);
    }

    private async Task<TenantPurgeStepCompletedIntegrationEvent?> PurgeAsync(Guid run, int attempt)
    {
        // El contexto lleva el tenant purgado, como en el handler (IntegrationEventTenantMiddleware).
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
            new GrowthTenantPurge(db),
            db,
            TimeProvider.System,
            NullLogger<TenantPurgeRequestedIntegrationEvent>.Instance,
            CancellationToken.None
        );
    }

    private sealed class FixedTenant(Guid tenantId) : ITenantContext
    {
        public Guid TenantId => tenantId;
        public bool HasTenant => true;

        public void SetTenant(Guid id) { }
    }
}
