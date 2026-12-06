using Microsoft.Data.SqlClient;

namespace TaxVision.BuildingBlocks.Testing.Integration;

/// <summary>
/// V2-F5-L11: siembra una fila por tabla y por oficina en una base temporal, leyendo el esquema de SQL Server, para
/// probar que la purga de una oficina no toca a la otra. Las FK quedan activas (el orden de borrado se prueba de
/// verdad); los CHECK se apagan porque los valores son de relleno.
/// </summary>
public sealed class TenantRowSeeder
{
    private readonly string _connectionString;
    private readonly Func<string, string, bool> _isTenantColumn;
    private readonly IReadOnlyDictionary<string, string> _links;
    private readonly Dictionary<(string Table, Guid Tenant), Dictionary<string, object?>> _rows = new();
    private Dictionary<string, TableInfo> _tables = new(StringComparer.OrdinalIgnoreCase);

    /// <param name="connectionString">Base temporal (nunca la local de la flota).</param>
    /// <param name="isTenantColumn">(tabla, columna) que lleva el id de la oficina; por defecto <c>TenantId</c>.</param>
    /// <param name="links">Referencias sin FK: <c>"Tabla.Columna" → "TablaPadre.Columna"</c>.</param>
    public TenantRowSeeder(
        string connectionString,
        Func<string, string, bool>? isTenantColumn = null,
        IReadOnlyDictionary<string, string>? links = null
    )
    {
        _connectionString = connectionString;
        _isTenantColumn =
            isTenantColumn ?? ((_, column) => string.Equals(column, "TenantId", StringComparison.OrdinalIgnoreCase));
        _links = links ?? new Dictionary<string, string>();
    }

    /// <summary>Tablas sembradas.</summary>
    public IReadOnlyCollection<string> Tables => _tables.Keys;

    /// <summary>Siembra, en orden de FK, una fila por tabla para cada oficina.</summary>
    public async Task SeedAsync(IReadOnlyList<Guid> tenants, IReadOnlyCollection<string>? skipTables = null)
    {
        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync();
        _tables = await ReadSchemaAsync(connection);
        foreach (var skip in skipTables ?? [])
            _tables.Remove(skip);

        await DisableChecksAsync(connection);
        var order = Order();
        foreach (var tenant in tenants)
        foreach (var table in order)
            _rows[(table.Name, tenant)] = await InsertAsync(connection, table, tenant);
    }

    /// <summary>Si la fila sembrada para la oficina sigue en la tabla.</summary>
    public async Task<bool> ExistsAsync(string table, Guid tenant)
    {
        var info = _tables[table];
        var row = _rows[(info.Name, tenant)];
        var keys = info.PrimaryKey.Count > 0 ? info.PrimaryKey : info.Columns.Select(c => c.Name).ToList();
        var match = keys.Where(k => row.TryGetValue(k, out var v) && v is not null).ToList();

        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText =
            $"SELECT COUNT(*) FROM {info.Quoted} WHERE "
            + string.Join(" AND ", match.Select((k, i) => $"[{k}] = @p{i}"));
        for (var i = 0; i < match.Count; i++)
            command.Parameters.AddWithValue($"@p{i}", row[match[i]]!);
        return (int)(await command.ExecuteScalarAsync())! > 0;
    }

    private async Task<Dictionary<string, object?>> InsertAsync(SqlConnection connection, TableInfo table, Guid tenant)
    {
        var values = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        var writable = table.Columns.Where(c => !c.IsIdentity && !c.IsComputed && !c.IsRowVersion).ToList();

        foreach (var column in writable)
            values[column.Name] = _isTenantColumn(table.Name, column.Name) ? tenant : Filler(table, column);

        foreach (var column in writable)
        {
            if (_isTenantColumn(table.Name, column.Name))
                continue;
            var reference = ReferenceOf(table, column.Name);
            if (reference is null)
                continue;

            var parentRow = string.Equals(reference.Value.Table, table.Name, StringComparison.OrdinalIgnoreCase)
                ? values
                : _rows.GetValueOrDefault((reference.Value.Table, tenant));
            values[column.Name] =
                parentRow?.GetValueOrDefault(reference.Value.Column)
                ?? (column.IsNullable ? null : values[column.Name]);
        }

        await using var command = connection.CreateCommand();
        var identity = table.Columns.FirstOrDefault(c => c.IsIdentity);
        command.CommandText =
            $"INSERT INTO {table.Quoted} ({string.Join(", ", writable.Select(c => $"[{c.Name}]"))}) "
            + $"VALUES ({string.Join(", ", writable.Select((c, i) => values[c.Name] is null ? "NULL" : $"@p{i}"))});"
            + (identity is null ? string.Empty : " SELECT CAST(SCOPE_IDENTITY() AS bigint);");
        if (writable.Count == 0)
            command.CommandText =
                $"INSERT INTO {table.Quoted} DEFAULT VALUES; SELECT CAST(SCOPE_IDENTITY() AS bigint);";
        // NULL va literal: un parámetro nulo sin tipo no entra en varbinary.
        for (var i = 0; i < writable.Count; i++)
            if (values[writable[i].Name] is { } value)
                command.Parameters.AddWithValue($"@p{i}", value);

        try
        {
            var inserted = await command.ExecuteScalarAsync();
            if (identity is not null)
                values[identity.Name] = Convert.ChangeType(inserted, identity.ClrType);
        }
        catch (SqlException ex)
        {
            throw new InvalidOperationException($"Could not seed {table.Name}: {ex.Message}", ex);
        }

        return values;
    }

    private (string Table, string Column)? ReferenceOf(TableInfo table, string column)
    {
        if (table.ForeignKeys.TryGetValue(column, out var fk))
            return fk;
        if (_links.TryGetValue($"{table.Name}.{column}", out var link))
        {
            var parts = link.Split('.');
            return (parts[0], parts[1]);
        }
        return null;
    }

    private static object? Filler(TableInfo table, ColumnInfo column)
    {
        if (column.IsNullable)
            return null;
        var text = Guid.NewGuid().ToString("N");
        return column.Type switch
        {
            "uniqueidentifier" => Guid.NewGuid(),
            "nvarchar" or "nchar" => Cut(text, column.MaxLength < 0 ? 32 : column.MaxLength / 2),
            "varchar" or "char" => Cut(text, column.MaxLength < 0 ? 32 : column.MaxLength),
            "int" => Random.Shared.Next(1, 1_000_000),
            "bigint" => (long)Random.Shared.Next(1, 1_000_000),
            "smallint" => (short)Random.Shared.Next(1, 30_000),
            "tinyint" => (byte)Random.Shared.Next(1, 250),
            "bit" => false,
            "decimal" or "numeric" or "money" or "smallmoney" => 1m,
            "float" => 1d,
            "real" => 1f,
            "datetime2" or "datetime" or "smalldatetime" or "date" => DateTime.UtcNow.Date,
            "datetimeoffset" => DateTimeOffset.UtcNow,
            "time" => TimeSpan.Zero,
            "varbinary" or "binary" => Guid.NewGuid().ToByteArray()[
                ..(column.MaxLength < 0 ? 16 : Math.Min(16, (int)column.MaxLength))
            ],
            "xml" => "<x/>",
            _ => throw new NotSupportedException($"{table.Name}.{column.Name}: type {column.Type} has no filler."),
        };
    }

    private static string Cut(string text, int length) => text[..Math.Max(1, Math.Min(text.Length, length))];

    /// <summary>Padres antes que hijas; en un ciclo, primero las que ya tienen listas sus FK obligatorias.</summary>
    private List<TableInfo> Order()
    {
        var placed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var order = new List<TableInfo>();
        var pending = _tables.Values.OrderBy(t => t.Name, StringComparer.Ordinal).ToList();
        while (pending.Count > 0)
        {
            var ready = pending.Where(t => ParentsPlaced(t, placed, onlyRequired: false)).ToList();
            if (ready.Count == 0)
                ready = pending.Where(t => ParentsPlaced(t, placed, onlyRequired: true)).Take(1).ToList();
            if (ready.Count == 0)
                throw new InvalidOperationException(
                    $"FK cycle without nullable columns: {string.Join(", ", pending.Select(t => t.Name))}"
                );
            foreach (var table in ready)
            {
                order.Add(table);
                placed.Add(table.Name);
                pending.Remove(table);
            }
        }
        return order;
    }

    private bool ParentsPlaced(TableInfo table, HashSet<string> placed, bool onlyRequired) =>
        table
            .Columns.Select(c => (Column: c, Reference: ReferenceOf(table, c.Name)))
            .Where(x => x.Reference is not null && (!onlyRequired || !x.Column.IsNullable))
            .All(x =>
                string.Equals(x.Reference!.Value.Table, table.Name, StringComparison.OrdinalIgnoreCase)
                || placed.Contains(x.Reference.Value.Table)
                || !_tables.ContainsKey(x.Reference.Value.Table)
            );

    private static async Task DisableChecksAsync(SqlConnection connection)
    {
        var statements = new List<string>();
        await using (var command = connection.CreateCommand())
        {
            command.CommandText = """
                SELECT QUOTENAME(OBJECT_SCHEMA_NAME(parent_object_id)) + N'.' + QUOTENAME(OBJECT_NAME(parent_object_id)),
                       QUOTENAME(name)
                  FROM sys.check_constraints;
                """;
            await using var reader = await command.ExecuteReaderAsync();
            while (await reader.ReadAsync())
                statements.Add($"ALTER TABLE {reader.GetString(0)} NOCHECK CONSTRAINT {reader.GetString(1)};");
        }
        if (statements.Count == 0)
            return;
        await using var disable = connection.CreateCommand();
        disable.CommandText = string.Join(Environment.NewLine, statements);
        await disable.ExecuteNonQueryAsync();
    }

    private static async Task<Dictionary<string, TableInfo>> ReadSchemaAsync(SqlConnection connection)
    {
        var tables = new Dictionary<string, TableInfo>(StringComparer.OrdinalIgnoreCase);
        await using (var command = connection.CreateCommand())
        {
            command.CommandText = """
                SELECT s.name, t.name, c.name, ty.name, c.max_length, c.is_nullable, c.is_identity, c.is_computed
                  FROM sys.tables t
                  JOIN sys.schemas s ON s.schema_id = t.schema_id
                  JOIN sys.columns c ON c.object_id = t.object_id
                  JOIN sys.types ty ON ty.user_type_id = c.user_type_id
                 WHERE s.name NOT IN (N'wolverine', N'sys') AND t.name <> N'__EFMigrationsHistory'
                 ORDER BY t.name, c.column_id;
                """;
            await using var reader = await command.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                var name = reader.GetString(1);
                if (!tables.TryGetValue(name, out var table))
                    tables[name] = table = new TableInfo(reader.GetString(0), name);
                var type = reader.GetString(3);
                table.Columns.Add(
                    new ColumnInfo(
                        reader.GetString(2),
                        type,
                        reader.GetInt16(4),
                        reader.GetBoolean(5),
                        reader.GetBoolean(6),
                        reader.GetBoolean(7),
                        type is "timestamp" or "rowversion"
                    )
                );
            }
        }

        await using (var command = connection.CreateCommand())
        {
            command.CommandText = """
                SELECT t.name, c.name
                  FROM sys.indexes i
                  JOIN sys.index_columns ic ON ic.object_id = i.object_id AND ic.index_id = i.index_id
                  JOIN sys.columns c ON c.object_id = ic.object_id AND c.column_id = ic.column_id
                  JOIN sys.tables t ON t.object_id = i.object_id
                 WHERE i.is_primary_key = 1;
                """;
            await using var reader = await command.ExecuteReaderAsync();
            while (await reader.ReadAsync())
                if (tables.TryGetValue(reader.GetString(0), out var table))
                    table.PrimaryKey.Add(reader.GetString(1));
        }

        await using (var command = connection.CreateCommand())
        {
            command.CommandText = """
                SELECT tp.name, cp.name, tr.name, cr.name
                  FROM sys.foreign_key_columns fkc
                  JOIN sys.tables tp ON tp.object_id = fkc.parent_object_id
                  JOIN sys.columns cp ON cp.object_id = fkc.parent_object_id AND cp.column_id = fkc.parent_column_id
                  JOIN sys.tables tr ON tr.object_id = fkc.referenced_object_id
                  JOIN sys.columns cr ON cr.object_id = fkc.referenced_object_id AND cr.column_id = fkc.referenced_column_id;
                """;
            await using var reader = await command.ExecuteReaderAsync();
            while (await reader.ReadAsync())
                if (tables.TryGetValue(reader.GetString(0), out var table))
                    table.ForeignKeys[reader.GetString(1)] = (reader.GetString(2), reader.GetString(3));
        }

        return tables;
    }

    private sealed record TableInfo(string Schema, string Name)
    {
        public List<ColumnInfo> Columns { get; } = [];
        public List<string> PrimaryKey { get; } = [];
        public Dictionary<string, (string Table, string Column)> ForeignKeys { get; } =
            new(StringComparer.OrdinalIgnoreCase);
        public string Quoted => $"[{Schema}].[{Name}]";
    }

    private sealed record ColumnInfo(
        string Name,
        string Type,
        short MaxLength,
        bool IsNullable,
        bool IsIdentity,
        bool IsComputed,
        bool IsRowVersion
    )
    {
        public Type ClrType =>
            Type switch
            {
                "int" => typeof(int),
                "smallint" => typeof(short),
                "tinyint" => typeof(byte),
                _ => typeof(long),
            };
    }
}
