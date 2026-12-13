using BuildingBlocks.Permissions;
using BuildingBlocks.Results;
using BuildingBlocks.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;
using TaxVision.Customer.Domain.Permissions;
using TaxVision.Customer.Infrastructure.Permissions;
using TaxVision.Customer.Infrastructure.Persistence;
using TaxVision.Customer.Infrastructure.Persistence.Repositories;

namespace TaxVision.Customer.Tests.Permissions;

/// <summary>La fila de permisos que otra petición guardó primero no puede tumbar la petición de la persona.</summary>
public sealed class PermissionsProjectionWriterTests
{
    private static readonly Guid TenantId = Guid.NewGuid();

    [Fact]
    public async Task A_row_saved_first_by_another_request_is_not_an_error_nor_breaks_later_saves()
    {
        await using var db = new CustomerDbContext(
            new DbContextOptionsBuilder<CustomerDbContext>()
                .UseInMemoryDatabase(Guid.NewGuid().ToString())
                .AddInterceptors(new TakenRowInterceptor())
                .Options,
            new FixedTenant()
        );
        var writer = new PermissionsProjectionWriter(
            new UserPermissionsProjectionRepository(db),
            db,
            NullLogger<PermissionsProjectionWriter>.Instance
        );

        await writer.PersistSnapshotAsync(
            TenantId,
            Guid.NewGuid(),
            new RemotePermissionsSnapshot(3, ["customer.read"], [Guid.NewGuid()])
        );

        Assert.Empty(db.ChangeTracker.Entries<UserPermissionsProjection>());
        await db.SaveChangesAsync();
    }

    /// <summary>Responde como el índice único mientras haya una fila nueva de permisos.</summary>
    private sealed class TakenRowInterceptor : SaveChangesInterceptor
    {
        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData,
            InterceptionResult<int> result,
            CancellationToken cancellationToken = default
        ) =>
            eventData.Context!.ChangeTracker.Entries<UserPermissionsProjection>().Any(x => x.State == EntityState.Added)
                ? throw new ConflictException("Persistence.UniqueConstraint", "A record already exists.")
                : ValueTask.FromResult(result);
    }

    private sealed class FixedTenant : ITenantContext
    {
        public Guid TenantId => PermissionsProjectionWriterTests.TenantId;
        public bool HasTenant => true;

        public void SetTenant(Guid tenantId) { }
    }
}
