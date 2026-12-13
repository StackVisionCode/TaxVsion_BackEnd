namespace TaxVision.CloudStorage.Domain.Providers;

/// <summary>D-93: permisos que se piden a cada proveedor. OneDrive solo su carpeta de la app.</summary>
public static class CloudProviderScopes
{
    public const string OneDrive = "openid profile email offline_access User.Read Files.ReadWrite.AppFolder";

    /// <summary>Lo que pedían las conexiones de OneDrive de antes: todo el OneDrive.</summary>
    public const string LegacyOneDrive = "openid profile email offline_access User.Read Files.ReadWrite";

    /// <summary>Drive (drive.file) y Dropbox (app folder) ya pedían lo mínimo; solo OneDrive cambió.</summary>
    public static bool IsBroaderThanNeeded(string provider, string? grantedScopes) =>
        provider == CloudProviderIds.OneDrive
        && (grantedScopes is null || grantedScopes.Split(' ').Contains("Files.ReadWrite"));

    /// <summary>Permisos con los que se refresca. Null = el proveedor no los pide al refrescar.</summary>
    public static string? ForRefresh(string provider, string? grantedScopes) =>
        provider == CloudProviderIds.OneDrive ? grantedScopes ?? LegacyOneDrive : grantedScopes;
}
