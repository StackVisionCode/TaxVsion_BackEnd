namespace BuildingBlocks.Quotas;

/// <summary>Estado de una reserva del libro.</summary>
public enum QuotaReservationStatus
{
    /// <summary>Cuenta en <c>Reserved</c> hasta confirmarse, liberarse o caducar.</summary>
    Reserved,

    /// <summary>La cantidad real pasó a <c>Used</c>.</summary>
    Committed,

    /// <summary>Liberada: sin confirmar, o unidad de capacidad devuelta tras confirmarse.</summary>
    Released,

    /// <summary>Caducó sin confirmarse.</summary>
    Expired,
}
