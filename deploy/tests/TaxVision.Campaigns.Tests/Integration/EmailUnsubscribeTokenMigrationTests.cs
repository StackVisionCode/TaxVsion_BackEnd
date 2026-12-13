extern alias BbTesting;

using BbTesting::TaxVision.BuildingBlocks.Testing.Integration;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using TaxVision.Campaigns.Infrastructure.Persistence;
using TaxVision.Campaigns.Infrastructure.Persistence.Repositories;
using Xunit;

namespace TaxVision.Campaigns.Tests.Integration;

/// <summary>
/// CA-23: la migración deja de guardar el token en claro y guarda su hash; los enlaces de baja ya enviados siguen
/// funcionando.
/// </summary>
public sealed class EmailUnsubscribeTokenMigrationTests : IAsyncLifetime
{
    private const string BeforeHashing = "20261211014131_KeepMarketingConsentProofAfterPurge";
    private MigrationTestDatabase _database = null!;

    public async Task InitializeAsync()
    {
        _database = new MigrationTestDatabase(CampaignsTestDatabase.ServerConnectionString, "cmpunsubtok");
        await using var db = NewContext();
        await db.GetService<IMigrator>().MigrateAsync(BeforeHashing);
    }

    public async Task DisposeAsync() => await _database.DisposeAsync();

    [Fact]
    public async Task A_link_sent_before_the_migration_still_unsubscribes()
    {
        var tenantId = Guid.NewGuid();
        var rowId = Guid.NewGuid();
        const string legacyToken = "legacy-token-sent-in-an-old-email-0123456789abcdef";
        await ExecuteAsync(
            """
            INSERT INTO [EmailUnsubscribes] ([Id], [TenantId], [Email], [Token], [CreatedAtUtc])
            VALUES (@id, @tenant, 'client@example.com', @token, SYSUTCDATETIME())
            """,
            new SqlParameter("@id", rowId),
            new SqlParameter("@tenant", tenantId),
            new SqlParameter("@token", legacyToken)
        );

        await using (var db = NewContext())
            await db.Database.MigrateAsync();

        Assert.Equal(
            0,
            await CountAsync(
                "SELECT COUNT(*) FROM sys.columns WHERE object_id = OBJECT_ID('EmailUnsubscribes') AND name = 'Token'"
            )
        );
        Assert.Equal(
            0,
            await CountAsync($"SELECT COUNT(*) FROM [EmailUnsubscribeTokens] WHERE [TokenHash] = '{legacyToken}'")
        );
        await using var check = NewContext();
        var found = await new EmailUnsubscribeRepository(check).FindByTokenAsync(legacyToken, CancellationToken.None);
        Assert.Equal(rowId, found?.Id);
    }

    private CampaignsDbContext NewContext() =>
        new(
            new DbContextOptionsBuilder<CampaignsDbContext>().UseSqlServer(_database.ConnectionString).Options,
            new CampaignsTestDatabase.FixedTenant(Guid.Empty)
        );

    private async Task ExecuteAsync(string sql, params SqlParameter[] parameters)
    {
        await using var connection = new SqlConnection(_database.ConnectionString);
        await connection.OpenAsync();
        await using var command = new SqlCommand(sql, connection);
        command.Parameters.AddRange(parameters);
        await command.ExecuteNonQueryAsync();
    }

    private async Task<int> CountAsync(string sql)
    {
        await using var connection = new SqlConnection(_database.ConnectionString);
        await connection.OpenAsync();
        await using var command = new SqlCommand(sql, connection);
        return (int)(await command.ExecuteScalarAsync())!;
    }
}
