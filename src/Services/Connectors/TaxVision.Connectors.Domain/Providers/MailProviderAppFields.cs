using System.Text.RegularExpressions;
using BuildingBlocks.Results;
using TaxVision.Connectors.Domain.Shared;

namespace TaxVision.Connectors.Domain.Providers;

/// <summary>Un dato de la app de un proveedor de correo.</summary>
public sealed record MailProviderAppField(string Name, bool IsSecret, Func<string, bool> IsValid);

/// <summary>Qué datos lleva la app de cada proveedor: Google en Gmail y Microsoft en Graph.</summary>
public static partial class MailProviderAppFields
{
    public const int MaxValueLength = 500;
    public const string DefaultDirectory = "common";

    public const string ClientId = "clientId";
    public const string ClientSecret = "clientSecret";
    public const string DirectoryId = "directoryId";
    public const string PushTopic = "pushTopic";
    public const string PushAudience = "pushAudience";

    private static readonly MailProviderAppField Secret = new(ClientSecret, true, value => value.Length >= 8);

    private static readonly IReadOnlyList<MailProviderAppField> Google =
    [
        new(ClientId, false, value => GoogleClientId().IsMatch(value)),
        Secret,
        new(PushTopic, false, value => GoogleTopic().IsMatch(value)),
        new(PushAudience, false, IsWebAddress),
    ];

    private static readonly IReadOnlyList<MailProviderAppField> Microsoft =
    [
        new(ClientId, false, value => Guid.TryParseExact(value, "D", out _)),
        Secret,
        new(DirectoryId, false, value => MicrosoftDirectory().IsMatch(value)),
    ];

    public static readonly IReadOnlyList<ProviderCode> Providers = [ProviderCode.Gmail, ProviderCode.Graph];

    /// <summary>Vacío = el proveedor no conecta con una app (IMAP).</summary>
    public static IReadOnlyList<MailProviderAppField> For(ProviderCode provider) =>
        provider switch
        {
            ProviderCode.Gmail => Google,
            ProviderCode.Graph => Microsoft,
            _ => [],
        };

    private static bool IsWebAddress(string value) =>
        Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.Scheme is "https" or "http";

    [GeneratedRegex(@"^[A-Za-z0-9_-]{1,170}\.apps\.googleusercontent\.com$", RegexOptions.None, 200)]
    private static partial Regex GoogleClientId();

    [GeneratedRegex(@"^projects/[a-z0-9.:-]+/topics/[A-Za-z][A-Za-z0-9._~+%-]{2,254}$", RegexOptions.None, 200)]
    private static partial Regex GoogleTopic();

    // "common", "organizations", el id del directorio o su dominio.
    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9.-]{0,252}$", RegexOptions.None, 200)]
    private static partial Regex MicrosoftDirectory();
}

public static class MailProviderAppErrors
{
    public static readonly Error NotSupported = new(
        "MailProviderApp.NotSupported",
        "This provider does not connect mailboxes through an app."
    );

    public static readonly Error ActorRequired = new(
        "MailProviderApp.ActorRequired",
        "The operator who makes the change is required."
    );

    public static readonly Error NotFound = new("MailProviderApp.NotFound", "This app does not exist.");

    public static readonly Error ConfirmationRequired = new(
        "MailProviderApp.ConfirmationRequired",
        "Changing the app must be confirmed."
    );

    public static readonly Error StillInUse = new(
        "MailProviderApp.StillInUse",
        "Mailboxes still use this app. It can be removed when none is left."
    );

    public static readonly Error IsCurrent = new(
        "MailProviderApp.IsCurrent",
        "The app in use can't be removed. Replace it first."
    );

    public static Error FieldRequired(string field) =>
        new("MailProviderApp.FieldRequired", $"The value of '{field}' is required.");

    public static Error FieldInvalid(string field) =>
        new("MailProviderApp.FieldInvalid", $"The value of '{field}' is not valid.");

    public static Error UnknownField(string field) =>
        new("MailProviderApp.UnknownField", $"'{field}' is not a field of this provider.");
}
