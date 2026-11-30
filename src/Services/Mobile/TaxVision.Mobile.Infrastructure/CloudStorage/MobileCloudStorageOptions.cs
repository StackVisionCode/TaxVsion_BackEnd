namespace TaxVision.Mobile.Infrastructure.CloudStorage;

/// <summary>Sección <c>Mobile:CloudStorage</c>. Local: http://localhost:5330. En Docker: http://cloudstorage-api:8080.</summary>
public sealed class MobileCloudStorageOptions
{
    public const string SectionName = "Mobile:CloudStorage";

    public string BaseUrl { get; set; } = "http://localhost:5330/";
}
