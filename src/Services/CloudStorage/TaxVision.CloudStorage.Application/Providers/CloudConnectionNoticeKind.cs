namespace TaxVision.CloudStorage.Application.Providers;

/// <summary>Avisos de External Drive a los administradores.</summary>
public enum CloudConnectionNoticeKind
{
    Suspended = 1,

    /// <summary>Faltan 7 días para revocar.</summary>
    GraceEnding = 2,
    Revoked = 3,
    ProviderRejected = 4,
}
