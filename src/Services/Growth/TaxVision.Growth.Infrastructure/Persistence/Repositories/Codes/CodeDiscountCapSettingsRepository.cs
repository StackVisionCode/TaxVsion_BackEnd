using Microsoft.EntityFrameworkCore;
using TaxVision.Codes.Application.Abstractions;
using TaxVision.Codes.Domain.Definitions;

namespace TaxVision.Growth.Infrastructure.Persistence.Repositories.Codes;

public sealed class CodeDiscountCapSettingsRepository(GrowthDbContext db) : ICodeDiscountCapSettingsRepository
{
    public Task<CodeDiscountCapSettings?> GetAsync(CancellationToken ct = default) =>
        db
            .CodeDiscountCapSettings.AsNoTracking()
            .SingleOrDefaultAsync(settings => settings.Id == CodeDiscountCapSettings.SingletonId, ct);

    public Task<CodeDiscountCapSettings?> GetForUpdateAsync(CancellationToken ct = default) =>
        db.CodeDiscountCapSettings.SingleOrDefaultAsync(
            settings => settings.Id == CodeDiscountCapSettings.SingletonId,
            ct
        );

    public async Task AddAsync(CodeDiscountCapSettings settings, CancellationToken ct = default) =>
        await db.CodeDiscountCapSettings.AddAsync(settings, ct);
}
