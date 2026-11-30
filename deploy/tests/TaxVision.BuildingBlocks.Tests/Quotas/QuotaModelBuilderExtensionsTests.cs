using BuildingBlocks.Quotas;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Xunit;

namespace TaxVision.BuildingBlocks.Tests.Quotas;

/// <summary>
/// Cada servicio que adopta el libro añade sus dos tablas en su propia base y esquema. Se construye el modelo de
/// SQL Server sin abrir conexión.
/// </summary>
public sealed class QuotaModelBuilderExtensionsTests
{
    [Fact]
    public void Counters_are_keyed_by_office_key_and_period()
    {
        using var db = new LedgerModelContext("signature");
        var counter = db.Model.FindEntityType(typeof(QuotaCounter))!;

        Assert.Equal("QuotaCounters", counter.GetTableName());
        Assert.Equal("signature", counter.GetSchema());
        Assert.Equal(
            ["TenantId", "Key", "PeriodKey"],
            counter.FindPrimaryKey()!.Properties.Select(p => p.Name).ToArray()
        );
    }

    [Fact]
    public void A_reservation_is_unique_per_office_key_and_operation()
    {
        using var db = new LedgerModelContext(null);
        var reservation = db.Model.FindEntityType(typeof(QuotaReservation))!;

        Assert.Equal("QuotaReservations", reservation.GetTableName());
        Assert.Null(reservation.GetSchema());
        Assert.Equal(
            ["TenantId", "Key", "OperationId"],
            reservation.FindPrimaryKey()!.Properties.Select(p => p.Name).ToArray()
        );
        Assert.Contains(
            reservation.GetIndexes(),
            i => i.Properties.Select(p => p.Name).SequenceEqual(["Status", "ExpiresAtUtc"])
        );
    }

    [Fact]
    public void The_status_is_stored_as_text()
    {
        using var db = new LedgerModelContext(null);
        var status = db.Model.FindEntityType(typeof(QuotaReservation))!.FindProperty(nameof(QuotaReservation.Status))!;

        Assert.Equal(typeof(string), status.GetTypeMapping().Converter?.ProviderClrType);
    }

    private sealed class LedgerModelContext(string? schema) : DbContext
    {
        public string? Schema { get; } = schema;

        protected override void OnConfiguring(DbContextOptionsBuilder options) =>
            options
                .UseSqlServer("Server=localhost;Database=model_only;Integrated Security=true")
                .ReplaceService<IModelCacheKeyFactory, SchemaKeyFactory>();

        protected override void OnModelCreating(ModelBuilder modelBuilder) => modelBuilder.ApplyQuotaLedger(Schema);
    }

    // Un modelo por esquema: EF lo cachea por tipo de contexto.
    private sealed class SchemaKeyFactory : IModelCacheKeyFactory
    {
        public object Create(DbContext context, bool designTime) =>
            (context.GetType(), (context as LedgerModelContext)?.Schema, designTime);
    }
}
