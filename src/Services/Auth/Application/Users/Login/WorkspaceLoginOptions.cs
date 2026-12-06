namespace TaxVision.Auth.Application.Users.Login;

/// <summary>Qué hace el login del CRM (<c>POST /auth/login</c>) con un operador de plataforma (V2-F4-L02).</summary>
public enum WorkspaceLoginPlatformAdminMode
{
    /// <summary>Entra como siempre.</summary>
    Allow,

    /// <summary>Entra, y queda un aviso en el log para medir quién sigue usando el CRM.</summary>
    Observe,

    /// <summary>Error genérico, igual que una clave mala: el operador entra por la consola.</summary>
    Reject,
}

/// <summary>Sección <c>Auth:WorkspaceLogin</c>. Sin configurar, no cambia nada.</summary>
public sealed class WorkspaceLoginOptions
{
    public const string SectionName = "Auth:WorkspaceLogin";

    public WorkspaceLoginPlatformAdminMode PlatformAdminMode { get; set; } = WorkspaceLoginPlatformAdminMode.Allow;
}
