namespace TaxVision.Auth.Domain.Platform;

public enum SecurityIncidentSeverity
{
    Low,
    Medium,
    High,
    Critical,
}

/// <summary>Cómo estaban los datos expuestos; decide si aplica el aviso a la FTC.</summary>
public enum SecurityIncidentDataEncryption
{
    Encrypted,
    NotEncrypted,
    KeyCompromised,
}

/// <summary>Open → Contained → Notifying → Closed, sin saltos ni vuelta atrás.</summary>
public enum SecurityIncidentStatus
{
    Open,
    Contained,
    Notifying,
    Closed,
}

/// <summary>Aviso hecho fuera del sistema y registrado aquí.</summary>
public enum SecurityIncidentNoticeKind
{
    Office,
    Ftc,
    Other,
}
