using System.Data;
using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Storage;

namespace TaxVision.Testing.TenantPurge;

/// <summary>Fila sembrada: su tabla, su clave primaria y si la tabla es de la oficina (TenantId o hija por FK).</summary>
public sealed record SeededRow(string Schema, string Table, IReadOnlyDictionary<string, object> Key, bool TenantScoped)
{
    public override string ToString() => $"{Schema}.{Table}";
}

/// <summary>
/// V2-F5-L11: siembra una fila por cada tabla con <c>TenantId</c> del modelo EF (más sus hijas y padres por FK) para
/// probar la purga contra SQL Server real. Se arma desde el modelo, así que una tabla nueva entra sola en la prueba.
/// Vínculo compartido por los proyectos de pruebas de los participantes (Compile Include).
/// </summary>
public static class TenantPurgeTestSeeder
{
    public const string TenantColumn = "TenantId";

    /// <summary>Valor propio de una columna (tabla, columna); null = el generado.</summary>
    public delegate object? ColumnValue(string table, string column);

    public static async Task<IReadOnlyList<SeededRow>> SeedAsync(
        DbContext db,
        Guid tenantId,
        ColumnValue? valueFor = null,
        CancellationToken ct = default
    )
    {
        var tables = db.Model.GetRelationalModel().Tables.ToList();
        var tenantScoped = TenantScopedTables(tables);
        var relevant = WithRequiredPrincipals(tenantScoped);

        var connection = db.Database.GetDbConnection();
        if (connection.State != ConnectionState.Open)
            await connection.OpenAsync(ct);

        var inserted = new Dictionary<ITable, Dictionary<string, object>>();
        var rows = new List<SeededRow>();
        foreach (var table in TopologicalOrder(relevant))
        {
            var values = await InsertAsync(db, connection, table, tenantId, inserted, valueFor, ct);
            inserted[table] = values;
            var key = table.PrimaryKey!.Columns.ToDictionary(c => c.Name, c => values[c.Name]);
            rows.Add(new SeededRow(table.Schema ?? "dbo", table.Name, key, tenantScoped.Contains(table)));
        }

        return rows;
    }

    public static async Task<bool> ExistsAsync(DbContext db, SeededRow row, CancellationToken ct = default)
    {
        var connection = db.Database.GetDbConnection();
        if (connection.State != ConnectionState.Open)
            await connection.OpenAsync(ct);

        await using var command = connection.CreateCommand();
        command.Transaction = db.Database.CurrentTransaction?.GetDbTransaction();
        var where = new List<string>();
        var i = 0;
        foreach (var (column, value) in row.Key)
        {
            where.Add($"[{column}] = @k{i}");
            AddParameter(command, $"@k{i}", value);
            i++;
        }

        command.CommandText = $"SELECT COUNT(*) FROM [{row.Schema}].[{row.Table}] WHERE {string.Join(" AND ", where)}";
        return Convert.ToInt32(await command.ExecuteScalarAsync(ct)) > 0;
    }

    /// <summary>Borra lo sembrado, hijas primero. Lo que un trigger protege se queda (base temporal).</summary>
    public static async Task CleanupAsync(DbContext db, IEnumerable<SeededRow> rows)
    {
        var connection = db.Database.GetDbConnection();
        if (connection.State != ConnectionState.Open)
            await connection.OpenAsync();

        foreach (var row in rows.Reverse())
        {
            try
            {
                await using var command = connection.CreateCommand();
                var where = new List<string>();
                var i = 0;
                foreach (var (column, value) in row.Key)
                {
                    where.Add($"[{column}] = @k{i}");
                    AddParameter(command, $"@k{i}", value);
                    i++;
                }

                command.CommandText = $"DELETE FROM [{row.Schema}].[{row.Table}] WHERE {string.Join(" AND ", where)}";
                await command.ExecuteNonQueryAsync();
            }
            catch (DbException)
            {
                // Tabla de solo inserción o fila con hijas ajenas: la base temporal se borra al terminar.
            }
        }
    }

    /// <summary>Tablas con TenantId y sus hijas por FK (sin TenantId propio).</summary>
    public static HashSet<ITable> TenantScopedTables(IReadOnlyCollection<ITable> tables)
    {
        var scoped = tables.Where(t => t.FindColumn(TenantColumn) is not null).ToHashSet();
        bool grew;
        do
        {
            grew = false;
            foreach (var table in tables)
            {
                if (scoped.Contains(table))
                    continue;
                if (
                    table.ForeignKeyConstraints.Any(fk =>
                        fk.PrincipalTable != table && scoped.Contains(fk.PrincipalTable)
                    )
                )
                    grew |= scoped.Add(table);
            }
        } while (grew);

        return scoped;
    }

    private static HashSet<ITable> WithRequiredPrincipals(HashSet<ITable> scoped)
    {
        var all = new HashSet<ITable>(scoped);
        bool grew;
        do
        {
            grew = false;
            foreach (var table in all.ToList())
            foreach (var fk in table.ForeignKeyConstraints.Where(IsRequired))
                grew |= fk.PrincipalTable != table && all.Add(fk.PrincipalTable);
        } while (grew);

        return all;
    }

    private static bool IsRequired(IForeignKeyConstraint fk) => fk.Columns.All(c => !c.IsNullable);

    private static List<ITable> TopologicalOrder(HashSet<ITable> tables)
    {
        var ordered = new List<ITable>();
        var pending = tables.OrderBy(t => t.Name, StringComparer.Ordinal).ToList();
        while (pending.Count > 0)
        {
            var ready = pending.FirstOrDefault(t =>
                t.ForeignKeyConstraints.Where(IsRequired)
                    .All(fk => fk.PrincipalTable == t || ordered.Contains(fk.PrincipalTable))
            );
            if (ready is null)
                throw new InvalidOperationException(
                    "Required foreign keys form a cycle: " + string.Join(", ", pending.Select(t => t.Name))
                );
            ordered.Add(ready);
            pending.Remove(ready);
        }

        return ordered;
    }

    private static async Task<Dictionary<string, object>> InsertAsync(
        DbContext db,
        DbConnection connection,
        ITable table,
        Guid tenantId,
        Dictionary<ITable, Dictionary<string, object>> inserted,
        ColumnValue? valueFor,
        CancellationToken ct
    )
    {
        var values = new Dictionary<string, object>();
        IColumn? identity = null;
        var discriminators = DiscriminatorValues(table);

        foreach (var column in table.Columns)
        {
            if (column.ComputedColumnSql is not null || column.IsRowVersion || IsRowVersionType(column))
                continue;
            if (IsIdentity(column))
            {
                identity = column;
                continue;
            }

            var value =
                valueFor?.Invoke(table.Name, column.Name) ?? ValueFor(column, tenantId, inserted, discriminators);
            if (value is not null)
                values[column.Name] = value;
        }

        await using var command = connection.CreateCommand();
        command.Transaction = db.Database.CurrentTransaction?.GetDbTransaction();
        var names = values.Keys.ToList();
        var sql =
            names.Count == 0
                ? $"INSERT INTO [{table.Schema ?? "dbo"}].[{table.Name}] DEFAULT VALUES;"
                : $"INSERT INTO [{table.Schema ?? "dbo"}].[{table.Name}] ({string.Join(", ", names.Select(n => $"[{n}]"))}) "
                    + $"VALUES ({string.Join(", ", names.Select((_, i) => $"@p{i}"))});";
        for (var i = 0; i < names.Count; i++)
            AddParameter(command, $"@p{i}", values[names[i]]);

        if (identity is null)
        {
            command.CommandText = sql;
            await command.ExecuteNonQueryAsync(ct);
        }
        else
        {
            command.CommandText = sql + " SELECT CAST(SCOPE_IDENTITY() AS bigint);";
            var id = await command.ExecuteScalarAsync(ct);
            values[identity.Name] = Convert.ChangeType(
                id!,
                Nullable.GetUnderlyingType(identity.ProviderClrType) ?? identity.ProviderClrType
            );
        }

        return values;
    }

    private static object? ValueFor(
        IColumn column,
        Guid tenantId,
        Dictionary<ITable, Dictionary<string, object>> inserted,
        Dictionary<string, object> discriminators
    )
    {
        if (column.Name == TenantColumn)
            return column.ProviderClrType == typeof(string) ? tenantId.ToString() : tenantId;

        foreach (var fk in column.Table.ForeignKeyConstraints)
        {
            var index = fk.Columns.ToList().IndexOf(column);
            if (index >= 0 && inserted.TryGetValue(fk.PrincipalTable, out var principal))
                return principal[fk.PrincipalColumns[index].Name];
        }

        if (discriminators.TryGetValue(column.Name, out var discriminator))
            return discriminator;

        return column.IsNullable ? null : Generate(column);
    }

    private static Dictionary<string, object> DiscriminatorValues(ITable table)
    {
        var values = new Dictionary<string, object>();
        foreach (var mapping in table.EntityTypeMappings)
        {
            if (mapping.TypeBase is not IEntityType entityType || entityType.ClrType.IsAbstract)
                continue;
            var property = entityType.FindDiscriminatorProperty();
            var value = entityType.GetDiscriminatorValue();
            if (property is null || value is null)
                continue;
            var column = table.FindColumn(property);
            if (column is not null)
                values.TryAdd(column.Name, value);
        }

        return values;
    }

    private static object Generate(IColumn column)
    {
        var type = Nullable.GetUnderlyingType(column.ProviderClrType) ?? column.ProviderClrType;
        if (type == typeof(Guid))
            return Guid.NewGuid();
        if (type == typeof(string))
        {
            var text = "t" + Guid.NewGuid().ToString("N");
            var max = MaxLength(column.StoreType);
            return max is { } length && length < text.Length ? text[..length] : text;
        }
        if (type == typeof(bool))
            return false;
        if (type == typeof(DateTime))
            return new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        if (type == typeof(DateTimeOffset))
            return new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        if (type == typeof(DateOnly))
            return new DateOnly(2026, 1, 1);
        if (type == typeof(TimeOnly))
            return TimeOnly.MinValue;
        if (type == typeof(TimeSpan))
            return TimeSpan.Zero;
        if (type == typeof(byte[]))
            return new byte[] { 1 };
        if (type.IsPrimitive || type == typeof(decimal))
            return Convert.ChangeType(0, type);

        throw new InvalidOperationException(
            $"No default value for {column.Table.Name}.{column.Name} ({column.StoreType}); pass one in valueFor."
        );
    }

    private static int? MaxLength(string storeType)
    {
        var open = storeType.IndexOf('(');
        if (open < 0)
            return null;
        var inner = storeType[(open + 1)..storeType.IndexOf(')')];
        return int.TryParse(inner, out var length) ? length : null;
    }

    private static bool IsIdentity(IColumn column) =>
        column.PropertyMappings.Any(m =>
            m.Property.GetValueGenerationStrategy() == SqlServerValueGenerationStrategy.IdentityColumn
        );

    private static bool IsRowVersionType(IColumn column) =>
        column.StoreType.Equals("rowversion", StringComparison.OrdinalIgnoreCase)
        || column.StoreType.Equals("timestamp", StringComparison.OrdinalIgnoreCase);

    private static void AddParameter(DbCommand command, string name, object value)
    {
        var parameter = command.CreateParameter();
        parameter.ParameterName = name;
        parameter.Value = value;
        command.Parameters.Add(parameter);
    }
}
