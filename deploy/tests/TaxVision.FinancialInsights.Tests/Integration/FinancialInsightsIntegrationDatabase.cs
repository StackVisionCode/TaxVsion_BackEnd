extern alias BbTesting;

using BbTesting::TaxVision.BuildingBlocks.Testing.Integration;
using BuildingBlocks.Security;
using BuildingBlocks.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using TaxVision.FinancialInsights.Infrastructure.Persistence;
using Xunit;

[assembly: TestFramework(TemporaryDatabaseTestFramework.TypeName, TemporaryDatabaseTestFramework.AssemblyName)]

namespace TaxVision.FinancialInsights.Tests.Integration;

/// <summary>
/// Base temporal de las T-INT de Financial Insights (BB-10), una por corrida: la flota no la lee. La base local solo
/// ubica el servidor.
/// </summary>
internal static class FinancialInsightsIntegrationDatabase
{
    private static readonly TemporaryTestDatabase Database = new(
        "financialinsights_tint",
        () =>
            Environment.GetEnvironmentVariable("FINANCIALINSIGHTS_DB_CONNECTION")
            ?? new ConfigurationBuilder()
                .AddUserSecrets("taxvision-financialinsights-development")
                .Build()
                .GetConnectionString("Default")
            ?? throw new InvalidOperationException(
                "Set FINANCIALINSIGHTS_DB_CONNECTION or the Api user-secrets to run this test."
            ),
        connection =>
        {
            using var db = new FinancialInsightsDbContext(
                new DbContextOptionsBuilder<FinancialInsightsDbContext>().UseSqlServer(connection).Options,
                new NoTenant()
            );
            db.Database.Migrate();
        }
    );

    public static string ConnectionString => Database.ConnectionString;

    public static FinancialInsightsDbContext NewContext(ISecretProtector? protector = null) =>
        new(
            new DbContextOptionsBuilder<FinancialInsightsDbContext>().UseSqlServer(ConnectionString).Options,
            new NoTenant(),
            protector
        );

    private sealed class NoTenant : ITenantContext
    {
        public Guid TenantId => Guid.Empty;
        public bool HasTenant => false;

        public void SetTenant(Guid id) { }
    }
}
