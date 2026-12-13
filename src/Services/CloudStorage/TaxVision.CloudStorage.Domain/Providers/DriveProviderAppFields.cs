using System.Text.RegularExpressions;
using BuildingBlocks.Results;

namespace TaxVision.CloudStorage.Domain.Providers;

/// <summary>Datos de la app de la plataforma en Google Drive, OneDrive y Dropbox: los mismos en los tres.</summary>
public static partial class DriveProviderAppFields
{
    public const int MaxValueLength = 500;
    public const string ClientId = "clientId";
    public const string ClientSecret = "clientSecret";

    public static readonly IReadOnlyList<string> All = [ClientId, ClientSecret];

    public static bool IsSecret(string field) => field == ClientSecret;

    /// <summary>El id tiene la forma de cada proveedor; el secreto solo un mínimo: lo valida el proveedor.</summary>
    public static bool IsValid(string provider, string field, string value) =>
        field == ClientSecret
            ? value.Length >= 8
            : provider switch
            {
                CloudProviderIds.GoogleDrive => GoogleClientId().IsMatch(value),
                CloudProviderIds.OneDrive => Guid.TryParseExact(value, "D", out _),
                CloudProviderIds.Dropbox => DropboxAppKey().IsMatch(value),
                _ => false,
            };

    [GeneratedRegex(@"^[A-Za-z0-9_-]{1,170}\.apps\.googleusercontent\.com$", RegexOptions.None, 200)]
    private static partial Regex GoogleClientId();

    [GeneratedRegex("^[A-Za-z0-9]{10,64}$", RegexOptions.None, 200)]
    private static partial Regex DropboxAppKey();
}

public static class DriveProviderAppErrors
{
    public static readonly Error NotSupported = new(
        "DriveProviderApp.NotSupported",
        "This provider does not connect drives through an app."
    );

    public static readonly Error ActorRequired = new(
        "DriveProviderApp.ActorRequired",
        "The operator who makes the change is required."
    );

    public static readonly Error NotFound = new("DriveProviderApp.NotFound", "This app does not exist.");

    public static readonly Error ConfirmationRequired = new(
        "DriveProviderApp.ConfirmationRequired",
        "Changing the app must be confirmed."
    );

    public static readonly Error StillInUse = new(
        "DriveProviderApp.StillInUse",
        "Drives still use this app. It can be removed when none is left."
    );

    public static readonly Error IsCurrent = new(
        "DriveProviderApp.IsCurrent",
        "The app in use can't be removed. Replace it first."
    );

    public static readonly Error ProviderUnreachable = new(
        "DriveProviderApp.Unreachable",
        "The provider couldn't be reached to check the app. Nothing was saved; try again."
    );

    public static Error CredentialsRejected(string? field) =>
        new(
            "DriveProviderApp.CredentialsRejected",
            field is null
                ? "The provider rejected this app. Nothing was saved."
                : $"The provider rejected the value of '{field}'. Nothing was saved."
        );

    public static Error FieldRequired(string field) =>
        new("DriveProviderApp.FieldRequired", $"The value of '{field}' is required.");

    public static Error FieldInvalid(string field) =>
        new("DriveProviderApp.FieldInvalid", $"The value of '{field}' is not valid.");

    public static Error UnknownField(string field) =>
        new("DriveProviderApp.UnknownField", $"'{field}' is not a field of this provider.");
}
