using BuildingBlocks.Persistence;
using TaxVision.Auth.Onboarding.Application.Abstractions;
using TaxVision.Auth.Onboarding.Domain.TenantOnboardings;

namespace TaxVision.Auth.Onboarding.Application.Sagas.Services;

/// <summary>
/// Detecta las preparaciones de oficina que dejaron de avanzar sin avisar un fallo (la confirmación de otro servicio se
/// perdió) y las registra como fallo del paso. Desde ahí siguen el camino normal: <see cref="OnboardingRetryProcessor"/>.
/// </summary>
public sealed class OnboardingStalledProvisioningProcessor(
    ITenantOnboardingRepository onboardings,
    IUnitOfWork unitOfWork,
    IOnboardingMetrics metrics
)
{
    private const int BatchSize = 50;

    public async Task<int> MarkStalledAsync(DateTime nowUtc, CancellationToken ct)
    {
        var candidates = await onboardings.GetStalledProvisioningAsync(
            nowUtc - TenantOnboarding.ProvisioningStalledAfter,
            BatchSize,
            ct
        );

        var marked = 0;
        foreach (var onboarding in candidates)
        {
            if (onboarding.MarkProvisioningStalled(nowUtc).IsFailure)
                continue;

            metrics.RecordFailed(onboarding.CurrentStep.ToString());
            marked++;
        }

        if (marked > 0)
            await unitOfWork.SaveChangesAsync(ct);
        return marked;
    }
}
