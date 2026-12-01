namespace TaxVision.Postmaster.Application.Providers;

public enum MailboxResolutionStatus
{
    Resolved,
    ProviderNotConfigured,

    /// <summary>La oficina eligió un buzón de envío y ya no está activo: sale por el sistema (SCR-PC).</summary>
    DefaultMailboxMissing,
}
