using BuildingBlocks.Jobs;
using BuildingBlocks.Web.Tenancy;
using TaxVision.Auth.Application.Abstractions;
using TaxVision.Auth.Infrastructure.Persistence;
using Wolverine;

namespace TaxVision.Auth.Api.Jobs;

/// <summary>
/// <see cref="IAuthUnitRunner"/> sobre <see cref="TransactionalJobUnit"/> con el AuthDbContext: scope, transacción y
/// outbox propios, fuera de la transacción de la petición que lo llama.
/// </summary>
public sealed class AuthUnitRunner(IServiceScopeFactory scopeFactory, ILogger<AuthUnitRunner> logger) : IAuthUnitRunner
{
    public async Task<AuthUnitOutcome> RunAsync(
        Guid tenantId,
        Func<IServiceProvider, IMessageBus, CancellationToken, Task<bool>> work,
        CancellationToken ct
    )
    {
        var result = await TransactionalJobUnit.RunAsync<AuthDbContext>(
            scopeFactory,
            (unit, token) =>
            {
                unit.Services.GetRequiredService<TenantContext>().SetTenant(tenantId);
                return work(unit.Services, unit.Outbox, token);
            },
            logger,
            ct
        );
        return result.Outcome switch
        {
            JobUnitOutcome.Committed => AuthUnitOutcome.Committed,
            JobUnitOutcome.Skipped => AuthUnitOutcome.Skipped,
            _ => AuthUnitOutcome.Failed,
        };
    }
}
