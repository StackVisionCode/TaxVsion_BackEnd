using BuildingBlocks.Persistence;
using BuildingBlocks.Results;
using TaxVision.FinancialInsights.Application.Platform;
using TaxVision.FinancialInsights.Domain.Imports;
using TaxVision.FinancialInsights.Domain.Platform;

namespace TaxVision.FinancialInsights.Application.Imports;

/// <summary>Categorías propias de una oficina, archivadas incluidas.</summary>
public interface IOfficeCategoryRepository
{
    Task<IReadOnlyList<OfficeCategory>> ListAsync(Guid tenantId, CancellationToken ct);

    Task AddAsync(OfficeCategory category, CancellationToken ct);
}

public sealed record OfficeCategoryView(Guid Id, string Name)
{
    public static OfficeCategoryView From(OfficeCategory category) => new(category.Id, category.Name);
}

/// <summary>Las categorías propias que la oficina puede elegir hoy, por nombre.</summary>
public sealed record ListOfficeCategoriesQuery(Guid TenantId);

/// <summary>Añade una categoría al catálogo de la oficina. Repetir el nombre devuelve la que ya existe.</summary>
public sealed record CreateOfficeCategoryCommand(Guid TenantId, Guid UserId, string? Name);

/// <summary>Deja de ofrecer una categoría propia. Los movimientos que la tienen la conservan.</summary>
public sealed record ArchiveOfficeCategoryCommand(Guid TenantId, Guid UserId, Guid CategoryId);

public static class ListOfficeCategoriesHandler
{
    public static async Task<IReadOnlyList<OfficeCategoryView>> Handle(
        ListOfficeCategoriesQuery query,
        IOfficeCategoryRepository categories,
        CancellationToken ct
    ) =>
        (await categories.ListAsync(query.TenantId, ct))
            .Where(c => c.IsActive)
            .OrderBy(c => c.Name, StringComparer.OrdinalIgnoreCase)
            .Select(OfficeCategoryView.From)
            .ToArray();
}

public static class CreateOfficeCategoryHandler
{
    public static async Task<Result<OfficeCategoryView>> Handle(
        CreateOfficeCategoryCommand command,
        IOfficeCategoryRepository categories,
        IOfficeCategoryPolicyRepository policies,
        IUnitOfWork unitOfWork,
        TimeProvider clock,
        CancellationToken ct
    )
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var created = OfficeCategory.Create(command.TenantId, command.Name, command.UserId, now);
        if (created.IsFailure)
            return Result.Failure<OfficeCategoryView>(created.Error);

        var existing = await categories.ListAsync(command.TenantId, ct);
        var same = existing.FirstOrDefault(c => c.NormalizedName == created.Value.NormalizedName);
        if (same is { IsActive: true })
            return Result.Success(OfficeCategoryView.From(same));

        var limit = (await policies.FindAsync(ct))?.Limit ?? OfficeCategoryPolicy.DefaultLimit;
        if (existing.Count(c => c.IsActive) >= limit)
            return Result.Failure<OfficeCategoryView>(FinancialInsightsErrors.CategoryLimitReached);

        // La que se archivó vuelve con su mismo id: los movimientos que la tenían no cambian.
        if (same is not null)
            same.Restore(created.Value.Name);
        else
            await categories.AddAsync(created.Value, ct);
        await unitOfWork.SaveChangesAsync(ct);
        return Result.Success(OfficeCategoryView.From(same ?? created.Value));
    }
}

public static class ArchiveOfficeCategoryHandler
{
    public static async Task<Result> Handle(
        ArchiveOfficeCategoryCommand command,
        IOfficeCategoryRepository categories,
        IUnitOfWork unitOfWork,
        TimeProvider clock,
        CancellationToken ct
    )
    {
        var category = (await categories.ListAsync(command.TenantId, ct)).FirstOrDefault(c =>
            c.Id == command.CategoryId
        );
        if (category is null)
            return Result.Failure(FinancialInsightsErrors.CategoryNotFound);
        if (category.Archive(command.UserId, clock.GetUtcNow().UtcDateTime))
            await unitOfWork.SaveChangesAsync(ct);
        return Result.Success();
    }
}
