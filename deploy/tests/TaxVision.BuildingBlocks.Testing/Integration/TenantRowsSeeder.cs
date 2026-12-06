using System.Data;
using Microsoft.Data.SqlClient;

namespace TaxVision.BuildingBlocks.Testing.Integration;

/// <summary>Una fila sembrada: su tabla, la oficina dueña (null = compartida o de sistema) y su clave primaria.</summary>
public sealed record SeededRow(string Table, Guid? TenantId, IReadOnlyDictionary<string, object> Key);

/// <summary>Relación sin FK en la base (p. ej. hija que guarda el id del padre sin restricción).</summary>
public sealed record LogicalForeignKey(string Table, string Column, string Principal, string PrincipalColumn = "Id");

/// <summary>
/// V2-F5-L11: siembra una fila por tabla y por oficina leyendo el catálogo de SQL Server, sin conocer las entidades.
/// Una tabla es de la oficina si tiene <c>TenantId</c> o cuelga por FK de una que lo tenga; las demás reciben una
/// sola fila compartida. Las tablas con <c>TenantId</c> nulo reciben además una fila de sistema (TenantId nulo).
/// Sirve para probar que la purga de una oficina deja intacta a la otra en todas sus tablas.
/// </summary>
public static class TenantRowsSeeder
{
    /// <summary>Devuelve el valor de una columna, o <see cref="Default"/> para el valor genérico.</summary>
    public delegate object? ColumnValue(string table, string column, Guid? tenantId);

    public static readonly object Default = new();

    public static async Task<IReadOnlyList<SeededRow>> SeedAsync(
        string connectionString,
        IReadOnlyList<Guid> tenants,
        ColumnValue? overrides = null,
        IReadOnlySet<string>? skipTables = null,
        IEnumerable<LogicalForeignKey>? logicalForeignKeys = null
    )
    {
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync();
        var schema = await Schema.ReadAsync(connection);
        foreach (var logical in logicalForeignKeys ?? [])
        {
            var child = schema.Tables[logical.Table];
            child.ForeignKeys.Add(
                new ForeignKey(logical.Principal, [(logical.Column, logical.PrincipalColumn)])
                {
                    IsOptional = child.Columns[logical.Column].IsNullable,
                }
            );
            schema.Tables[logical.Principal].Referenced.Add(logical.PrincipalColumn);
        }
        var tables = schema
            .Tables.Values.Where(t => skipTables is null || !skipTables.Contains(t.Name))
            .ToDictionary(t => t.Name, StringComparer.OrdinalIgnoreCase);
        var tenantScoped = TenantScoped(tables);
        var order = InsertionOrder(tables);

        var rows = new List<SeededRow>();
        // Valores de cada fila por (tabla, oficina); la compartida va con Guid.Empty.
        var inserted = new Dictionary<(string, Guid), Dictionary<string, object?>>();
        var counter = 0;

        foreach (var table in order)
        {
            if (tenantScoped.Contains(table.Name))
            {
                foreach (var tenant in tenants)
                    rows.Add(
                        await InsertAsync(connection, table, tenant, tenant, inserted, overrides, () => ++counter)
                    );
                if (table.Columns.TryGetValue("TenantId", out var tenantColumn) && tenantColumn.IsNullable)
                    rows.Add(await InsertAsync(connection, table, null, null, inserted, overrides, () => ++counter));
            }
            else
            {
                rows.Add(await InsertAsync(connection, table, null, null, inserted, overrides, () => ++counter));
            }
        }

        return rows;
    }

    /// <summary>
    /// Filas que no quedaron como se esperaba tras purgar <paramref name="purged"/>: las suyas fuera de
    /// <paramref name="keptTables"/> deben desaparecer; todas las demás (otra oficina, compartidas) deben seguir.
    /// </summary>
    public static async Task<IReadOnlyList<string>> PurgeProblemsAsync(
        string connectionString,
        IEnumerable<SeededRow> rows,
        Guid purged,
        IReadOnlySet<string>? keptTables = null
    )
    {
        var problems = new List<string>();
        foreach (var row in rows)
        {
            var shouldExist = row.TenantId != purged || keptTables?.Contains(row.Table) == true;
            if (await ExistsAsync(connectionString, row) != shouldExist)
                problems.Add(
                    $"{row.Table} ({row.TenantId?.ToString() ?? "shared"}) {(shouldExist ? "was deleted" : "is still there")}"
                );
        }
        return problems;
    }

    /// <summary>Si la fila sigue en la base.</summary>
    public static async Task<bool> ExistsAsync(string connectionString, SeededRow row)
    {
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        var i = 0;
        var where = string.Join(
            " AND ",
            row.Key.Select(k =>
            {
                command.Parameters.AddWithValue($"@k{i}", k.Value);
                return $"[{k.Key}] = @k{i++}";
            })
        );
        command.CommandText = $"SELECT COUNT(*) FROM {Quote(row.Table)} WHERE {where}";
        return (int)(await command.ExecuteScalarAsync())! > 0;
    }

    private static async Task<SeededRow> InsertAsync(
        SqlConnection connection,
        Table table,
        Guid? owner,
        Guid? tenantValue,
        Dictionary<(string, Guid), Dictionary<string, object?>> inserted,
        ColumnValue? overrides,
        Func<int> next
    )
    {
        var values = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);

        // Claves foráneas: la fila del padre de la misma oficina (o la compartida).
        foreach (var fk in table.ForeignKeys.Where(f => !f.IsSelf))
        {
            var parent =
                (owner is { } o && inserted.TryGetValue((fk.Principal, o), out var mine)) ? mine
                : inserted.TryGetValue((fk.Principal, Guid.Empty), out var shared) ? shared
                : null;
            foreach (var (column, principalColumn) in fk.Columns)
            {
                if (parent is null)
                {
                    if (!table.Columns[column].IsNullable)
                        throw new InvalidOperationException(
                            $"{table.Name}.{column} needs a row in {fk.Principal} that was not seeded."
                        );
                    values.TryAdd(column, null);
                }
                else
                {
                    values[column] = parent[principalColumn];
                }
            }
        }

        foreach (var column in table.Columns.Values)
        {
            if (column.IsIdentity || column.IsComputed || column.IsRowVersion || values.ContainsKey(column.Name))
                continue;

            var custom = overrides?.Invoke(table.Name, column.Name, tenantValue) ?? Default;
            if (!ReferenceEquals(custom, Default))
            {
                values[column.Name] = custom;
                continue;
            }

            if (string.Equals(column.Name, "TenantId", StringComparison.OrdinalIgnoreCase))
            {
                values[column.Name] = tenantValue;
                continue;
            }

            var isKey =
                table.PrimaryKey.Contains(column.Name, StringComparer.OrdinalIgnoreCase)
                || table.Referenced.Contains(column.Name);
            var isSelfFk = table.ForeignKeys.Any(f =>
                f.IsSelf && f.Columns.Any(c => string.Equals(c.Column, column.Name, StringComparison.OrdinalIgnoreCase))
            );
            if (isSelfFk)
            {
                if (column.IsNullable)
                {
                    values[column.Name] = null;
                    continue;
                }
            }
            else if (!isKey && (column.HasDefault || column.IsNullable))
            {
                // Lo opcional se deja vacío o con su valor por defecto.
                if (column.IsNullable && !column.HasDefault)
                    values[column.Name] = null;
                continue;
            }

            values[column.Name] = ValueFor(column, next());
        }

        // Una FK a sí misma obligatoria apunta a la propia fila.
        foreach (var fk in table.ForeignKeys.Where(f => f.IsSelf))
        foreach (var (column, principalColumn) in fk.Columns)
            if (!table.Columns[column].IsNullable)
                values[column] = values[principalColumn];

        await using var command = connection.CreateCommand();
        var names = values.Keys.ToList();
        command.CommandText =
            names.Count == 0
                ? $"INSERT INTO {Quote(table.Name)} DEFAULT VALUES"
                : $"INSERT INTO {Quote(table.Name)} ({string.Join(", ", names.Select(n => $"[{n}]"))}) VALUES ({string.Join(", ", names.Select((_, i) => $"@p{i}"))})";
        for (var i = 0; i < names.Count; i++)
            command.Parameters.Add(Parameter($"@p{i}", table.Columns[names[i]], values[names[i]]));
        var identity = table.Columns.Values.FirstOrDefault(c => c.IsIdentity);
        if (identity is not null)
            command.CommandText += "; SELECT CAST(SCOPE_IDENTITY() AS bigint)";

        try
        {
            var scalar = await command.ExecuteScalarAsync();
            if (identity is not null)
                values[identity.Name] = Convert.ChangeType(scalar, identity.ClrType);
        }
        catch (SqlException ex)
        {
            throw new InvalidOperationException($"Seeding {table.Name} failed: {ex.Message}", ex);
        }

        inserted[(table.Name, owner ?? Guid.Empty)] = values;
        var key = table.PrimaryKey.ToDictionary(k => k, k => values[k]!, StringComparer.OrdinalIgnoreCase);
        return new SeededRow(table.Name, owner, key);
    }

    private static SqlParameter Parameter(string name, Column column, object? value)
    {
        var parameter = new SqlParameter(name, value ?? DBNull.Value);
        if (value is null)
            parameter.SqlDbType = column.SqlDbType;
        return parameter;
    }

    private static object ValueFor(Column column, int n) =>
        column.Type switch
        {
            "uniqueidentifier" => Guid.NewGuid(),
            "nvarchar" or "varchar" or "nchar" or "char" or "ntext" or "text" => Text(column, n),
            "int" => n,
            "bigint" => (long)n,
            "smallint" => (short)(n % short.MaxValue),
            "tinyint" => (byte)(n % 250),
            "bit" => false,
            "decimal" or "numeric" or "money" or "smallmoney" => 0m,
            "float" => 0d,
            "real" => 0f,
            "datetime2" or "datetime" or "smalldatetime" or "date" => new DateTime(
                2026,
                1,
                1,
                0,
                0,
                0,
                DateTimeKind.Utc
            ),
            "datetimeoffset" => new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero),
            "time" => TimeSpan.Zero,
            "varbinary" or "binary" or "image" => new byte[] { 1 },
            "xml" => "<x/>",
            _ => throw new NotSupportedException($"Column type {column.Type} is not supported by the seeder."),
        };

    private static string Text(Column column, int n)
    {
        var text = $"s{n}-{Guid.NewGuid():N}";
        return column.MaxChars is > 0 and var max && text.Length > max ? text[..max] : text;
    }

    private static HashSet<string> TenantScoped(Dictionary<string, Table> tables)
    {
        var scoped = new HashSet<string>(
            tables.Values.Where(t => t.Columns.ContainsKey("TenantId")).Select(t => t.Name),
            StringComparer.OrdinalIgnoreCase
        );
        bool changed;
        do
        {
            changed = false;
            foreach (var table in tables.Values.Where(t => !scoped.Contains(t.Name)))
                if (table.ForeignKeys.Any(f => !f.IsSelf && !f.IsOptional && scoped.Contains(f.Principal)))
                    changed |= scoped.Add(table.Name);
        } while (changed);
        return scoped;
    }

    // Padres primero; las FK opcionales no ordenan (se llenan si el padre ya está).
    private static List<Table> InsertionOrder(Dictionary<string, Table> tables)
    {
        var order = new List<Table>();
        var done = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var pending = tables.Values.OrderBy(t => t.Name, StringComparer.Ordinal).ToList();
        while (pending.Count > 0)
        {
            var ready = pending
                .Where(t =>
                    t.ForeignKeys.Where(f => !f.IsSelf && !f.IsOptional && tables.ContainsKey(f.Principal))
                        .All(f => done.Contains(f.Principal))
                )
                .ToList();
            if (ready.Count == 0)
                throw new InvalidOperationException(
                    "Cyclic required foreign keys: " + string.Join(", ", pending.Select(t => t.Name))
                );
            // Primero las que ya tienen hechos también sus padres opcionales (así su FK opcional se llena).
            var complete = ready
                .Where(t =>
                    t.ForeignKeys.Where(f => !f.IsSelf && tables.ContainsKey(f.Principal))
                        .All(f => done.Contains(f.Principal))
                )
                .ToList();
            foreach (var table in complete.Count > 0 ? complete : ready)
            {
                order.Add(table);
                done.Add(table.Name);
                pending.Remove(table);
            }
        }
        return order;
    }

    private static string Quote(string table)
    {
        var parts = table.Split('.');
        return string.Join(".", parts.Select(p => $"[{p}]"));
    }

    private sealed record Column(
        string Name,
        string Type,
        int MaxChars,
        bool IsNullable,
        bool IsIdentity,
        bool IsComputed,
        bool HasDefault
    )
    {
        public bool IsRowVersion => Type is "timestamp" or "rowversion";

        public Type ClrType =>
            Type switch
            {
                "int" => typeof(int),
                "bigint" => typeof(long),
                "smallint" => typeof(short),
                "tinyint" => typeof(byte),
                _ => typeof(decimal),
            };

        public SqlDbType SqlDbType =>
            Type switch
            {
                "uniqueidentifier" => SqlDbType.UniqueIdentifier,
                "int" => SqlDbType.Int,
                "bigint" => SqlDbType.BigInt,
                "smallint" => SqlDbType.SmallInt,
                "tinyint" => SqlDbType.TinyInt,
                "bit" => SqlDbType.Bit,
                "decimal" or "numeric" => SqlDbType.Decimal,
                "datetime2" => SqlDbType.DateTime2,
                "datetime" => SqlDbType.DateTime,
                "date" => SqlDbType.Date,
                "datetimeoffset" => SqlDbType.DateTimeOffset,
                "time" => SqlDbType.Time,
                "varbinary" or "binary" => SqlDbType.VarBinary,
                "float" => SqlDbType.Float,
                "real" => SqlDbType.Real,
                "varchar" => SqlDbType.VarChar,
                _ => SqlDbType.NVarChar,
            };
    }

    private sealed record ForeignKey(string Principal, List<(string Column, string PrincipalColumn)> Columns)
    {
        public bool IsSelf { get; init; }
        public bool IsOptional { get; init; }
    }

    private sealed class Table(string name)
    {
        public string Name { get; } = name;
        public Dictionary<string, Column> Columns { get; } = new(StringComparer.OrdinalIgnoreCase);
        public List<string> PrimaryKey { get; } = [];
        public List<ForeignKey> ForeignKeys { get; } = [];

        // Columnas a las que apunta alguna FK: siempre llevan valor explícito.
        public HashSet<string> Referenced { get; } = new(StringComparer.OrdinalIgnoreCase);
    }

    private sealed class Schema
    {
        public Dictionary<string, Table> Tables { get; } = new(StringComparer.OrdinalIgnoreCase);

        public static async Task<Schema> ReadAsync(SqlConnection connection)
        {
            var schema = new Schema();
            const string Columns = """
                SELECT IIF(s.name = 'dbo', t.name, s.name + '.' + t.name), c.name, ty.name, c.max_length, c.is_nullable, c.is_identity,
                       c.is_computed, CAST(CASE WHEN c.default_object_id <> 0 THEN 1 ELSE 0 END AS bit)
                FROM sys.tables t
                JOIN sys.schemas s ON s.schema_id = t.schema_id
                JOIN sys.columns c ON c.object_id = t.object_id
                JOIN sys.types ty ON ty.user_type_id = c.user_type_id
                WHERE t.is_ms_shipped = 0 AND t.name <> '__EFMigrationsHistory' AND s.name <> 'wolverine'
                ORDER BY t.name, c.column_id
                """;
            await using (var command = new SqlCommand(Columns, connection))
            await using (var reader = await command.ExecuteReaderAsync())
            {
                while (await reader.ReadAsync())
                {
                    var tableName = reader.GetString(0);
                    if (!schema.Tables.TryGetValue(tableName, out var table))
                        schema.Tables[tableName] = table = new Table(tableName);
                    var type = reader.GetString(2);
                    var maxBytes = reader.GetInt16(3);
                    var maxChars =
                        maxBytes < 0 ? 0
                        : type is "nvarchar" or "nchar" ? maxBytes / 2
                        : maxBytes;
                    table.Columns[reader.GetString(1)] = new Column(
                        reader.GetString(1),
                        type,
                        maxChars,
                        reader.GetBoolean(4),
                        reader.GetBoolean(5),
                        reader.GetBoolean(6),
                        reader.GetBoolean(7)
                    );
                }
            }

            const string Keys = """
                SELECT IIF(s.name = 'dbo', t.name, s.name + '.' + t.name), c.name
                FROM sys.indexes i
                JOIN sys.tables t ON t.object_id = i.object_id
                JOIN sys.schemas s ON s.schema_id = t.schema_id
                JOIN sys.index_columns ic ON ic.object_id = i.object_id AND ic.index_id = i.index_id
                JOIN sys.columns c ON c.object_id = ic.object_id AND c.column_id = ic.column_id
                WHERE i.is_primary_key = 1
                ORDER BY t.name, ic.key_ordinal
                """;
            await using (var command = new SqlCommand(Keys, connection))
            await using (var reader = await command.ExecuteReaderAsync())
            {
                while (await reader.ReadAsync())
                    if (schema.Tables.TryGetValue(reader.GetString(0), out var table))
                        table.PrimaryKey.Add(reader.GetString(1));
            }

            const string ForeignKeys = """
                SELECT fk.object_id, IIF(ps.name = 'dbo', pt.name, ps.name + '.' + pt.name),
                       IIF(rs.name = 'dbo', rt.name, rs.name + '.' + rt.name), pc.name, rc.name
                FROM sys.foreign_keys fk
                JOIN sys.foreign_key_columns fkc ON fkc.constraint_object_id = fk.object_id
                JOIN sys.tables pt ON pt.object_id = fk.parent_object_id
                JOIN sys.schemas ps ON ps.schema_id = pt.schema_id
                JOIN sys.tables rt ON rt.object_id = fk.referenced_object_id
                JOIN sys.schemas rs ON rs.schema_id = rt.schema_id
                JOIN sys.columns pc ON pc.object_id = fkc.parent_object_id AND pc.column_id = fkc.parent_column_id
                JOIN sys.columns rc ON rc.object_id = fkc.referenced_object_id AND rc.column_id = fkc.referenced_column_id
                ORDER BY fk.object_id, fkc.constraint_column_id
                """;
            var byConstraint = new Dictionary<int, (string Child, ForeignKey Fk)>();
            await using (var command = new SqlCommand(ForeignKeys, connection))
            await using (var reader = await command.ExecuteReaderAsync())
            {
                while (await reader.ReadAsync())
                {
                    var id = reader.GetInt32(0);
                    if (!byConstraint.TryGetValue(id, out var entry))
                        byConstraint[id] = entry = (reader.GetString(1), new ForeignKey(reader.GetString(2), []));
                    entry.Fk.Columns.Add((reader.GetString(3), reader.GetString(4)));
                }
            }

            foreach (var (child, fk) in byConstraint.Values)
            {
                if (!schema.Tables.TryGetValue(child, out var table))
                    continue;
                if (schema.Tables.TryGetValue(fk.Principal, out var principal))
                    foreach (var column in fk.Columns)
                        principal.Referenced.Add(column.PrincipalColumn);
                table.ForeignKeys.Add(
                    fk with
                    {
                        IsSelf = string.Equals(child, fk.Principal, StringComparison.OrdinalIgnoreCase),
                        IsOptional = fk.Columns.All(c => table.Columns[c.Column].IsNullable),
                    }
                );
            }

            return schema;
        }
    }
}
