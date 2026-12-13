using System.Text.RegularExpressions;
using BuildingBlocks.Results;

namespace TaxVision.Sms.Domain.Providers;

/// <summary>Nombres de los campos tal como viajan en la API y se guardan en la BD.</summary>
public static class SmsProviderFields
{
    public const string BaseUrl = "baseUrl";
    public const string SenderId = "senderId";
    public const string AccountSid = "accountSid";
    public const string AuthToken = "authToken";
    public const string ApiKey = "apiKey";
    public const string Credential = "credential";
    public const string WebhookSecret = "webhookSecret";

    /// <summary>CA-05: número aparte solo para códigos. Opcional.</summary>
    public const string CodesSenderId = "codesSenderId";
}

/// <summary>Un campo de un proveedor: si es secreto, si es obligatorio, si rota (24 h con el anterior) y su formato.</summary>
public sealed record SmsProviderFieldDefinition(
    string Name,
    bool IsSecret,
    bool Required,
    bool Rotates,
    Func<string, bool> IsValid
);

public sealed record SmsProviderDefinition(string Code, IReadOnlyList<SmsProviderFieldDefinition> Fields)
{
    public SmsProviderFieldDefinition? Find(string name) =>
        Fields.FirstOrDefault(field => string.Equals(field.Name, name, StringComparison.Ordinal));
}

/// <summary>
/// Proveedores de SMS que se configuran desde la consola. Los mapeos de petición y respuesta del genérico siguen en
/// appsettings.json: son código, no credenciales.
/// </summary>
public static partial class SmsProviderDefinitions
{
    public const int MaxValueLength = 500;

    private static readonly SmsProviderFieldDefinition Sender = new(
        SmsProviderFields.SenderId,
        false,
        true,
        false,
        value => SenderFormat().IsMatch(value)
    );

    // CA-05: número aparte para códigos, mismo formato que el remitente.
    private static readonly SmsProviderFieldDefinition CodesSender = new(
        SmsProviderFields.CodesSenderId,
        false,
        false,
        false,
        value => SenderFormat().IsMatch(value)
    );

    private static readonly SmsProviderFieldDefinition WebhookSecret = new(
        SmsProviderFields.WebhookSecret,
        true,
        false,
        true,
        IsToken
    );

    private static readonly SmsProviderFieldDefinition PublicUrl = new(
        SmsProviderFields.BaseUrl,
        false,
        true,
        false,
        IsPublicHttpsUrl
    );

    public static IReadOnlyList<SmsProviderDefinition> All { get; } =
    [
        // Twilio firma sus webhooks con el AuthToken: por eso rota.
        new(
            "twilio",
            [
                new(SmsProviderFields.AccountSid, false, true, false, value => AccountSidFormat().IsMatch(value)),
                new(SmsProviderFields.AuthToken, true, true, true, value => IsToken(value) && !value.Contains(':')),
                Sender,
                CodesSender,
            ]
        ),
        new(
            "infobip",
            [
                new(SmsProviderFields.BaseUrl, false, true, false, IsInfobipUrl),
                new(SmsProviderFields.ApiKey, true, true, false, IsToken),
                Sender,
                CodesSender,
                WebhookSecret,
            ]
        ),
        new(
            "generic",
            [
                PublicUrl,
                new(SmsProviderFields.Credential, true, false, false, IsToken),
                Sender,
                CodesSender,
                WebhookSecret,
            ]
        ),
        new(
            "textmaxx",
            [
                PublicUrl,
                new(SmsProviderFields.Credential, true, true, false, IsToken),
                Sender,
                CodesSender,
                WebhookSecret,
            ]
        ),
    ];

    public static SmsProviderDefinition? For(string code) => All.FirstOrDefault(definition => definition.Code == code);

    private static bool IsToken(string value) => value.Length <= MaxValueLength && !value.Any(char.IsWhiteSpace);

    // La URL recibe la credencial: https, puerto normal y un dominio público (nunca una IP ni un host interno).
    private static bool IsPublicHttpsUrl(string value) =>
        Uri.TryCreate(value, UriKind.Absolute, out var uri)
        && uri.Scheme == Uri.UriSchemeHttps
        && uri.IsDefaultPort
        && uri.UserInfo.Length == 0
        && uri.HostNameType == UriHostNameType.Dns
        && uri.Host.Contains('.')
        && !uri.Host.EndsWith(".internal", StringComparison.OrdinalIgnoreCase)
        && !uri.Host.EndsWith(".local", StringComparison.OrdinalIgnoreCase);

    private static bool IsInfobipUrl(string value) =>
        IsPublicHttpsUrl(value)
        && new Uri(value).Host is var host
        && (host == "api.infobip.com" || host.EndsWith(".api.infobip.com", StringComparison.Ordinal));

    [GeneratedRegex("^AC[0-9a-fA-F]{32}$")]
    private static partial Regex AccountSidFormat();

    // Número E.164, Messaging Service Sid o remitente alfanumérico.
    [GeneratedRegex("^[A-Za-z0-9+][A-Za-z0-9 ._-]{1,39}$")]
    private static partial Regex SenderFormat();
}

public static class SmsProviderErrors
{
    public static readonly Error NotSupported = new(
        "SmsProvider.NotSupported",
        "This SMS provider can't be configured from the console."
    );

    public static readonly Error ActorRequired = new("SmsProvider.ActorRequired", "Actor user id is required.");

    public static readonly Error OrderInvalid = new(
        "SmsProvider.OrderInvalid",
        $"Choose from 1 to {SmsRoutingPolicy.MaxProviders} different providers."
    );

    public static readonly Error CodeNumberRequired = new(
        "SmsProvider.CodeNumberRequired",
        "Add a code number to a provider in the sending order first."
    );

    public static readonly Error CodeSendingInvalid = new(
        "SmsProvider.CodeSendingInvalid",
        "Choose one number for everything or a separate number for codes."
    );

    public static readonly Error RoutingMissing = new("SmsProvider.RoutingMissing", "Save the sending order first.");

    public static readonly Error CredentialRequired = new(
        "SmsProvider.CredentialRequired",
        "Type the credential again to change the server."
    );

    public static Error NotConfigured(string? code) =>
        new("SmsProvider.NotConfigured", $"'{Safe(code)}' has no saved credentials, so it can't send messages.");

    public static Error UnknownField(string name) =>
        new("SmsProvider.UnknownField", $"The field '{Safe(name)}' doesn't exist for this provider.");

    public static Error FieldRequired(string name) =>
        new("SmsProvider.FieldRequired", $"The field '{name}' is required.");

    // Nunca repite el valor: puede ser una llave real.
    public static Error FieldInvalid(string name) =>
        new("SmsProvider.FieldInvalid", $"The value of '{name}' doesn't have the expected format.");

    private static string Safe(string? name) =>
        name is null ? string.Empty
        : name.Length <= 40 ? name
        : name[..40];
}
