namespace TaxVision.CloudStorage.Domain.Providers;

/// <summary>Estado de una conexión de External Drive (Google Drive, OneDrive o Dropbox).</summary>
public enum CloudConnectionState
{
    /// <summary>Con derecho y token válido: copia y respalda.</summary>
    Active = 0,

    /// <summary>La oficina perdió el derecho: no copia; el token se conserva cifrado y no se usa.</summary>
    Suspended = 1,

    /// <summary>Terminó la gracia o el proveedor rechazó el token: token borrado; hay que volver a autorizar.</summary>
    Revoked = 2,

    /// <summary>La oficina la desconectó.</summary>
    Disconnected = 3,
}
