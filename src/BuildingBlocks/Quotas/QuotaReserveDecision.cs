namespace BuildingBlocks.Quotas;

/// <summary>Resultado de pedir una reserva.</summary>
public enum QuotaReserveDecision
{
    Reserved,

    /// <summary>La operación ya tenía su reserva: no se consume dos veces.</summary>
    AlreadyReserved,

    /// <summary>No cabe: no queda nada reservado.</summary>
    Exceeded,
}
