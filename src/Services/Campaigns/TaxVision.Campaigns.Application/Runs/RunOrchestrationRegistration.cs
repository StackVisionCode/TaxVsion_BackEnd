using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using TaxVision.Campaigns.Application.Campaigns.Channels;
using TaxVision.Campaigns.Application.FreeChannels;
using TaxVision.Campaigns.Application.Runs.Audience;
using TaxVision.Campaigns.Application.Runs.Commands;
using TaxVision.Campaigns.Application.Scheduling.Commands;
using TaxVision.Campaigns.Application.Scheduling.Consumers;

namespace TaxVision.Campaigns.Application.Runs;

/// <summary>Colaboradores de los handlers de runs y agendados (CMP-13).</summary>
public static class RunOrchestrationRegistration
{
    public static IServiceCollection AddCampaignRunOrchestration(this IServiceCollection services)
    {
        services.AddScoped<CampaignAudienceService>();
        services.AddScoped<CampaignChannelAvailability>();
        services.AddScoped<CampaignRunStarter>();
        services.AddScoped<CampaignRunDispatcher>();
        services.AddScoped<ScheduledRunOpener>();
        services.AddScoped<ScheduleOffboardingResolver>();
        // CMP-016/017/019: límites de Push e In-App al abrir, aplazar y agendar.
        services.AddScoped<FreeChannelGuard>();
        // PD1: elegibles y excluidos por canal en la vista previa.
        services.AddScoped<AudienceEligibilityPreview>();
        // CMP-014/015: cuota del mes de Push e In-App sobre el libro común; el regulador del resumen es por instancia.
        services.AddScoped<FreeChannelQuota>();
        services.TryAddSingleton<FreeChannelUsageThrottle>();
        services.TryAddSingleton(TimeProvider.System);
        return services;
    }
}
