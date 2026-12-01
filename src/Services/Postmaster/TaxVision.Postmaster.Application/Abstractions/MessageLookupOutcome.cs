namespace TaxVision.Postmaster.Application.Abstractions;

/// <summary>Lo que respondió Connectors al buscar un envío en los enviados del buzón.</summary>
public enum MessageLookupOutcome
{
    Found,
    NotFound,

    /// <summary>El proveedor no permite buscarlo (SMTP manual): queda sin confirmar.</summary>
    Unsupported,

    /// <summary>No se pudo preguntar ahora (red, token): se reintenta en otra vuelta.</summary>
    Unavailable,
}
