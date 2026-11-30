namespace TaxVision.CloudStorage.Domain.Providers;

/// <summary>Proveedores de External Drive que CloudStorage sabe usar.</summary>
public static class CloudProviderIds
{
    public const string GoogleDrive = "google-drive";
    public const string OneDrive = "onedrive";
    public const string Dropbox = "dropbox";

    public static IReadOnlyList<string> All { get; } = [GoogleDrive, OneDrive, Dropbox];

    public static bool IsKnown(string? providerId) => providerId is GoogleDrive or OneDrive or Dropbox;
}
