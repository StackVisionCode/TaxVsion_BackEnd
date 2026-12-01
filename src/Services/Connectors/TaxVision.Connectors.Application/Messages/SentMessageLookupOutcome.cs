namespace TaxVision.Connectors.Application.Messages;

/// <summary>Respuesta de la búsqueda por Message-ID. Viaja como texto en camelCase (<c>found</c>, <c>notFound</c>…).</summary>
public enum SentMessageLookupOutcome
{
    Found,
    NotFound,
    Unsupported,
    Unavailable,
}
