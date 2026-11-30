using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;

namespace BuildingBlocks.Quotas;

/// <summary>
/// Inserciones del libro como sentencias directas: no pasan por el change tracker, así no guardan de rebote los
/// cambios pendientes del servicio. Tabla y esquema salen del modelo del DbContext.
/// </summary>
internal sealed class QuotaLedgerSql
{
    private readonly ISqlGenerationHelper _sql;
    private readonly string _counters;
    private readonly string _reservations;

    public QuotaLedgerSql(DbContext db)
    {
        _sql = db.GetService<ISqlGenerationHelper>();
        _counters = Table<QuotaCounter>(db);
        _reservations = Table<QuotaReservation>(db);
    }

    /// <summary>Parámetros: {0} oficina, {1} clave, {2} período, {3} ahora.</summary>
    public string InsertCounterIfMissing =>
        $"INSERT INTO {_counters} ({C("TenantId")}, {C("Key")}, {C("PeriodKey")}, {C("Used")}, {C("Reserved")}, "
        + $"{C("Sequence")}, {C("UpdatedAtUtc")}) SELECT {{0}}, {{1}}, {{2}}, 0, 0, 0, {{3}} "
        + $"WHERE NOT EXISTS (SELECT 1 FROM {_counters} WHERE {C("TenantId")} = {{0}} AND {C("Key")} = {{1}} "
        + $"AND {C("PeriodKey")} = {{2}})";

    /// <summary>Parámetros: {0} oficina, {1} clave, {2} operación, {3} período, {4} cantidad, {5} estado, {6} ahora, {7} caducidad.</summary>
    public string InsertReservation(bool withExpiry) =>
        $"INSERT INTO {_reservations} ({C("TenantId")}, {C("Key")}, {C("OperationId")}, {C("PeriodKey")}, "
        + $"{C("Amount")}, {C("CommittedAmount")}, {C("Status")}, {C("ExpiresAtUtc")}, {C("CreatedAtUtc")}, "
        + $"{C("ClosedAtUtc")}) VALUES ({{0}}, {{1}}, {{2}}, {{3}}, {{4}}, NULL, {{5}}, "
        + (withExpiry ? "{7}" : "NULL")
        + ", {6}, NULL)";

    private string C(string column) => _sql.DelimitIdentifier(column);

    private string Table<T>(DbContext db)
    {
        var entity =
            db.Model.FindEntityType(typeof(T))
            ?? throw new InvalidOperationException(
                $"{typeof(T).Name} is not mapped. Call modelBuilder.ApplyQuotaLedger() in OnModelCreating."
            );
        return _sql.DelimitIdentifier(entity.GetTableName()!, entity.GetSchema());
    }
}
