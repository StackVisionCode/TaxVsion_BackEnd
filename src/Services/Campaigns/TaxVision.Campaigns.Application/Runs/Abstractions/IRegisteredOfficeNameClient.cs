namespace TaxVision.Campaigns.Application.Runs.Abstractions;

/// <summary>Nombre con el que se registró la oficina, para las que todavía no guardaron su perfil.</summary>
public interface IRegisteredOfficeNameClient
{
    /// <summary>Nunca lanza: <c>null</c> si Auth no responde.</summary>
    Task<string?> GetAsync(Guid tenantId, CancellationToken ct);
}
