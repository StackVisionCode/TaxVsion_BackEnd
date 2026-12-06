namespace TaxVision.Calendar.Domain.PublicBookings;

/// <summary>Qué pasa con las demos futuras de un anfitrión que se quita o se pausa. Quitar siempre traspasa.</summary>
public enum HostUpcomingPolicy
{
    /// <summary>A otro anfitrión libre a la misma hora (el de menor carga); la que no cabe queda para reprogramar.</summary>
    Handover = 0,

    /// <summary>Siguen con el mismo anfitrión (solo al pausar).</summary>
    Keep = 1,
}
