using Microsoft.EntityFrameworkCore;
using TaxVision.Auth.Infrastructure.Persistence;

namespace TaxVision.Auth.Tests.Architecture;

// El catálogo de permisos es semilla del modelo: todo cambio en PermissionCatalog necesita su migración.
public sealed class AuthModelSnapshotTests
{
    [Fact]
    public void Model_matches_the_last_migration()
    {
        using var db = new AuthDbContextFactory().CreateDbContext([]);

        Assert.False(db.Database.HasPendingModelChanges());
    }
}
