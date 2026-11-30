using Microsoft.Extensions.DependencyInjection;

namespace BuildingBlocks.Web.ActorTypeAuthorization;

public static class ApplicationAuthorizationExtensions
{
    /// <summary>
    /// Registra <see cref="ApplicationAuthorizationFilter"/>. Opcional: solo lo llama el servicio que usa
    /// <c>[AllowApplications]</c> y registra su <c>IApplicationAccessModeSource</c>.
    /// </summary>
    public static IMvcBuilder AddApplicationAuthorization(this IMvcBuilder builder) =>
        builder.AddMvcOptions(options => options.Filters.Add<ApplicationAuthorizationFilter>());
}
