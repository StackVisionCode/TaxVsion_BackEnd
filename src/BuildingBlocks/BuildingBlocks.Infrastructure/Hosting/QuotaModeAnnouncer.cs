using BuildingBlocks.Messaging.SubscriptionIntegrationEvents;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Wolverine;

namespace BuildingBlocks.Infrastructure.Hosting;

/// <summary>
/// Inv. 08 F3 (pieza opcional y aditiva): al arrancar, ya con Wolverine en marcha, publica el modo de cada cupo del
/// servicio para sembrar la proyección de Subscription. Lo que falla se registra y no tumba el host; el próximo
/// arranque lo vuelve a publicar.
/// </summary>
public sealed class QuotaModeAnnouncer(
    IServiceScopeFactory scopeFactory,
    IHostApplicationLifetime lifetime,
    ILogger<QuotaModeAnnouncer> logger
) : DeferredStartupHostedService(lifetime, logger)
{
    protected override async Task ExecuteAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();
        foreach (var source in scope.ServiceProvider.GetServices<IQuotaModeSource>())
        foreach (var mode in await source.CurrentAsync(cancellationToken))
        {
            await bus.PublishAsync(
                QuotaEnforcementModeChangedIntegrationEvent.For(
                    mode.Key,
                    mode.OwnerContext,
                    mode.Mode,
                    mode.ChangedAtUtc,
                    $"startup:{mode.OwnerContext}"
                )
            );
            logger.LogInformation(
                "Quota mode announced: {Key} is {Mode} in {Owner}.",
                mode.Key,
                mode.Mode,
                mode.OwnerContext
            );
        }
    }
}

public static class QuotaModeAnnouncerServiceCollectionExtensions
{
    /// <summary>Registra la fuente del servicio y el anuncio de arranque (una sola vez por host).</summary>
    public static IServiceCollection AddQuotaModeAnnouncer<TSource>(this IServiceCollection services)
        where TSource : class, IQuotaModeSource
    {
        services.AddScoped<IQuotaModeSource, TSource>();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IHostedService, QuotaModeAnnouncer>());
        return services;
    }

    /// <summary>Cupos cuyo modo no se puede cambiar (siempre hacen cumplir): se anuncian tal cual al arrancar.</summary>
    public static IServiceCollection AddFixedQuotaModes(
        this IServiceCollection services,
        params QuotaModeAnnouncement[] modes
    )
    {
        services.AddSingleton<IQuotaModeSource>(new FixedQuotaModeSource(modes));
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IHostedService, QuotaModeAnnouncer>());
        return services;
    }
}

/// <summary>Fuente de modos fijos (p. ej. almacenamiento o documentos con IA, que siempre hacen cumplir).</summary>
public sealed class FixedQuotaModeSource(IReadOnlyList<QuotaModeAnnouncement> modes) : IQuotaModeSource
{
    public Task<IReadOnlyList<QuotaModeAnnouncement>> CurrentAsync(CancellationToken ct) => Task.FromResult(modes);
}
