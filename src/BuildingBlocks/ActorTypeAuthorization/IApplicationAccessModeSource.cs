namespace BuildingBlocks.ActorTypeAuthorization;

/// <summary>
/// Modo vigente del control de aplicación. Opcional: lo implementa el servicio que usa <c>[AllowApplications]</c>; sin
/// implementación registrada el filtro se comporta como <see cref="ApplicationAccessMode.Off"/>.
/// </summary>
public interface IApplicationAccessModeSource
{
    Task<ApplicationAccessMode> GetModeAsync(CancellationToken ct);
}
