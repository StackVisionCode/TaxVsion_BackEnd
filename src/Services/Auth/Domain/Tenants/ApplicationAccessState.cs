namespace TaxVision.Auth.Domain.Tenants;

/// <summary>Estado calculado del derecho de la oficina a una aplicación. No se guarda: sale de la fecha de pérdida.</summary>
public enum ApplicationAccessState
{
    Allowed,
    Grace,
    NotIncluded,
}
