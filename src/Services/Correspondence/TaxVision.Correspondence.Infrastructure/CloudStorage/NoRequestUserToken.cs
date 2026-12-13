using TaxVision.Correspondence.Application.Abstractions;

namespace TaxVision.Correspondence.Infrastructure.CloudStorage;

/// <summary>Fuera de la Api (jobs, hosts de prueba) no hay empleado: cualquier chequeo con su identidad falla cerrado.</summary>
internal sealed class NoRequestUserToken : IRequestUserToken
{
    public string? Current => null;
}
