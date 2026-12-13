using BuildingBlocks.Messaging.ClientFormsIntegrationEvents;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace BuildingBlocks.Infrastructure.Security;

public static class ProtectedPayloadRegistration
{
    public static IServiceCollection AddProtectedPayloadProtection(
        this IServiceCollection services,
        IConfiguration configuration
    )
    {
        services.AddRotatingSecretProtection(configuration);
        // F3-01 (D-69): con Encryption:Transport, los mensajes entre servicios usan esa clave (la misma en todos) y
        // la clave de Encryption queda solo para los datos del servicio. Sin esa sección, igual que antes.
        var transport = configuration.GetSection("Encryption:Transport");
        if (!string.IsNullOrWhiteSpace(transport["MasterKey"]))
        {
            var options = transport.Get<RotatingSecretProtectionOptions>() ?? new RotatingSecretProtectionOptions();
            services.TryAddSingleton<IProtectedPayloadCodec>(_ => new JsonProtectedPayloadCodec(
                new AesGcmRotatingSecretProtector(Options.Create(options))
            ));
            return services;
        }

        services.TryAddSingleton<IProtectedPayloadCodec, JsonProtectedPayloadCodec>();
        return services;
    }
}
