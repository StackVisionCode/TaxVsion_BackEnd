using BuildingBlocks.Security;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace BuildingBlocks.Infrastructure.Security;

public static class SecretProtectionRegistration
{
    /// <summary>
    /// Registra <see cref="ISecretProtector"/> (AES-256-GCM, clave <c>Encryption:MasterKey</c>)
    /// como singleton. Es idempotente: no reemplaza un protector ya registrado por el servicio.
    /// </summary>
    public static IServiceCollection AddSecretProtection(this IServiceCollection services)
    {
        services.TryAddSingleton<ISecretProtector, AesGcmSecretProtector>();
        // F3-01 (D-69): el mismo protector re-cifra lo que quedó con la clave anterior.
        services.TryAddSingleton<ISecretReProtector>(sp =>
            sp.GetRequiredService<ISecretProtector>() as ISecretReProtector
            ?? throw new InvalidOperationException("The registered ISecretProtector cannot re-protect values.")
        );
        return services;
    }
}
