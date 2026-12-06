using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Xunit;

namespace TaxVision.Testing.TenantPurge;

/// <summary>V2-F5-L11: comprobaciones comunes de los participantes de la purga.</summary>
public static class TenantPurgeTestAssertions
{
    /// <summary>
    /// Toda entidad con TenantId (o hija por FK de una) está en la lista de borrado o en la de conservadas, y nada de
    /// las listas falta en el modelo. Así nadie olvida una tabla nueva.
    /// </summary>
    public static void EveryTenantEntityIsListed(IModel model, IEnumerable<Type> purged, IEnumerable<Type> retained)
    {
        var listed = purged.Concat(retained).ToHashSet();
        var types = model.GetEntityTypes().Where(e => !e.IsOwned()).ToList();
        var scoped = types.Where(e => e.FindProperty(TenantPurgeTestSeeder.TenantColumn) is not null).ToHashSet();
        bool grew;
        do
        {
            grew = false;
            foreach (var type in types.Where(t => !scoped.Contains(t)))
            {
                if (
                    type.GetForeignKeys()
                        .Any(fk => fk.PrincipalEntityType != type && scoped.Contains(fk.PrincipalEntityType))
                )
                    grew |= scoped.Add(type);
            }
        } while (grew);

        var unlisted = scoped
            .Where(e => !IsListed(e, listed))
            .Select(e => e.ClrType.Name)
            .OrderBy(n => n, StringComparer.Ordinal)
            .ToList();
        var stale = listed
            .Where(t => model.FindEntityType(t) is null)
            .Select(t => t.Name)
            .OrderBy(n => n, StringComparer.Ordinal)
            .ToList();

        Assert.True(unlisted.Count == 0, "Not purged nor retained: " + string.Join(", ", unlisted));
        Assert.True(stale.Count == 0, "Listed but not in the model: " + string.Join(", ", stale));
        Assert.Empty(purged.Intersect(retained));
    }

    /// <summary>
    /// La oficina purgada perdió todo salvo lo conservado; la otra oficina quedó intacta en todas las tablas.
    /// </summary>
    public static async Task TargetPurgedAndOtherIntactAsync(
        DbContext db,
        IReadOnlyList<SeededRow> target,
        IReadOnlyList<SeededRow> other,
        IEnumerable<Type> retained
    )
    {
        var retainedTables = RetainedTables(db, retained);
        var failures = new List<string>();
        foreach (var row in target.Where(r => r.TenantScoped))
        {
            var keep = retainedTables.Contains(row.ToString());
            var exists = await TenantPurgeTestSeeder.ExistsAsync(db, row);
            if (exists != keep)
                failures.Add(keep ? $"{row} (retained) was deleted" : $"{row} was not deleted");
        }

        foreach (var row in other)
        {
            if (!await TenantPurgeTestSeeder.ExistsAsync(db, row))
                failures.Add($"{row} of the other office was deleted");
        }

        Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
        Assert.Contains(target, r => r.TenantScoped);
    }

    /// <summary>Filas sembradas de la oficina que la purga debe borrar (todas salvo las conservadas).</summary>
    public static int PurgeableCount(DbContext db, IReadOnlyList<SeededRow> target, IEnumerable<Type> retained)
    {
        var retainedTables = RetainedTables(db, retained);
        return target.Count(r => r.TenantScoped && !retainedTables.Contains(r.ToString()));
    }

    private static HashSet<string> RetainedTables(DbContext db, IEnumerable<Type> retained) =>
        RetainedTables(db.Model, retained);

    /// <summary>Tablas (esquema.tabla) de lo conservado, con las de sus tipos propios (owned).</summary>
    public static HashSet<string> RetainedTables(IModel model, IEnumerable<Type> retained)
    {
        var roots = retained.ToHashSet();
        var tables = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entityType in model.GetEntityTypes())
        {
            var root = entityType;
            while (root.FindOwnership() is { } ownership)
                root = ownership.PrincipalEntityType;
            if (IsListed(root, roots) && entityType.GetTableName() is { } table)
                tables.Add($"{entityType.GetSchema() ?? "dbo"}.{table}");
        }

        return tables;
    }

    private static bool IsListed(IEntityType entityType, HashSet<Type> listed)
    {
        for (IEntityType? type = entityType; type is not null; type = type.BaseType)
        {
            if (listed.Contains(type.ClrType))
                return true;
        }

        return false;
    }
}
