using BuildingBlocks.Persistence;
using Microsoft.Extensions.DependencyInjection;
using TaxVision.Tenant.Application.Brands.Abstractions;
using TaxVision.Tenant.Domain.Brands;
using TaxVision.Tenant.Domain.Enums;
using Xunit;

namespace TaxVision.Tenant.Tests.Integration;

/// <summary>
/// Regresión del bug de EF: agregar un hijo (color/asset) con PK Guid ya asignada a un aggregate
/// YA cargado y trackeado se trataba como Modified (UPDATE 0 filas → DbUpdateConcurrencyException)
/// en vez de Added (INSERT). El fix es <c>ValueGeneratedNever()</c> en las PK (guardrail #10). Corre
/// contra SQL real vía la factory.
/// </summary>
public sealed class TenantBrandPersistenceTests : IClassFixture<TenantApiFactory>
{
    private readonly TenantApiFactory factory;

    public TenantBrandPersistenceTests(TenantApiFactory factory) => this.factory = factory;

    [Fact]
    public async Task Adding_an_asset_and_a_color_to_a_loaded_brand_inserts_them()
    {
        var tenantId = Guid.NewGuid();

        // 1) Crear el brand vacío y guardarlo.
        await InScopeAsync(
            async (repo, uow) =>
            {
                var brand = TenantBrand.Create(tenantId, BrandSurface.Crm, DateTime.UtcNow);
                await repo.AddAsync(brand);
                await uow.SaveChangesAsync();
            }
        );

        // 2) Cargarlo (ya trackeado desde la DB) y agregarle un asset + un color, guardar.
        //    Sin ValueGeneratedNever esto lanzaba DbUpdateConcurrencyException.
        await InScopeAsync(
            async (repo, uow) =>
            {
                var brand = await repo.GetAsync(tenantId, BrandSurface.Crm);
                Assert.NotNull(brand);
                var setAsset = brand!.SetAssetPending(
                    BrandAssetKey.Logo,
                    Guid.NewGuid(),
                    "image/png",
                    100,
                    null,
                    null,
                    DateTime.UtcNow
                );
                Assert.True(setAsset.IsSuccess);
                var setColor = brand.SetColor(BrandColorToken.Primary, "#1E466B", DateTime.UtcNow);
                Assert.True(setColor.IsSuccess);
                await uow.SaveChangesAsync();
            }
        );

        // 3) Recargar y verificar que persistieron.
        await InScopeAsync(
            async (repo, _) =>
            {
                var brand = await repo.GetAsync(tenantId, BrandSurface.Crm);
                Assert.NotNull(brand);
                Assert.Single(brand!.Assets);
                Assert.Single(brand.Colors);
            }
        );
    }

    // El índice único admite el vigente y su reemplazo; al confirmar, borra uno y cambia el otro en el mismo guardado.
    [Fact]
    public async Task A_replacement_lives_next_to_the_current_logo_until_it_is_confirmed()
    {
        var tenantId = Guid.NewGuid();
        var (current, next) = (Guid.NewGuid(), Guid.NewGuid());
        await InScopeAsync(
            async (repo, uow) =>
            {
                var brand = TenantBrand.Create(tenantId, BrandSurface.Crm, DateTime.UtcNow);
                brand.SetAssetPending(BrandAssetKey.Logo, current, "image/png", 100, null, null, DateTime.UtcNow);
                brand.ConfirmAsset(BrandAssetKey.Logo, current, "image/png", 100, null, null, DateTime.UtcNow);
                await repo.AddAsync(brand);
                await uow.SaveChangesAsync();
            }
        );
        await InScopeAsync(
            async (repo, uow) =>
            {
                var brand = await repo.GetAsync(tenantId, BrandSurface.Crm);
                brand!.SetAssetPending(BrandAssetKey.Logo, next, "image/png", 100, null, null, DateTime.UtcNow);
                await uow.SaveChangesAsync();
            }
        );
        await InScopeAsync(
            async (repo, uow) =>
            {
                var brand = await repo.GetByAssetFileIdAsync(tenantId, next);
                Assert.Equal(2, brand!.Assets.Count);
                brand.ConfirmAsset(BrandAssetKey.Logo, next, "image/png", 100, null, null, DateTime.UtcNow);
                await uow.SaveChangesAsync();
            }
        );
        await InScopeAsync(
            async (repo, _) =>
                Assert.Equal(next, Assert.Single((await repo.GetAsync(tenantId, BrandSurface.Crm))!.Assets).FileId)
        );
    }

    private async Task InScopeAsync(Func<ITenantBrandRepository, IUnitOfWork, Task> action)
    {
        using var scope = factory.Services.CreateScope();
        var repo = scope.ServiceProvider.GetRequiredService<ITenantBrandRepository>();
        var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        await action(repo, uow);
    }
}
