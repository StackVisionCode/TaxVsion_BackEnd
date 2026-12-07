using System.Globalization;
using System.Net.Mail;
using BuildingBlocks.Results;
using BuildingBlocks.Security;

namespace TaxVision.Notification.Domain.Emailing.Accounts;

/// <summary>Nombres de los campos tal como viajan en la API y se guardan en la BD.</summary>
public static class PlatformEmailAccountFields
{
    public const string Transport = "transport";
    public const string Host = "host";
    public const string Port = "port";
    public const string UseTls = "useTls";
    public const string Username = "username";
    public const string Password = "password";
    public const string ApiKey = "apiKey";
    public const string FromAddress = "fromAddress";
    public const string FromName = "fromName";
    public const string MaxPerMinute = "maxPerMinute";
    public const string WebhookSecret = "webhookSecret";
}

/// <summary>Cómo salen los correos de campaña: por SMTP o por la API HTTP de SMTP2GO.</summary>
public static class CampaignEmailTransports
{
    public const string Smtp = "smtp";
    public const string Api = "api";
}

/// <summary>Un campo. <see cref="OnlyForTransport"/>: solo cuenta con ese transporte; null = siempre.</summary>
public sealed record PlatformEmailAccountFieldDefinition(
    string Name,
    bool IsSecret,
    bool Required,
    Func<string, bool> IsValid,
    string? OnlyForTransport = null,
    bool Rotates = false
)
{
    public bool AppliesTo(string? transport) => OnlyForTransport is null || OnlyForTransport == transport;
}

public sealed record PlatformEmailAccountDefinition(
    string Code,
    IReadOnlyList<PlatformEmailAccountFieldDefinition> Fields
)
{
    public PlatformEmailAccountFieldDefinition? Find(string name) =>
        Fields.FirstOrDefault(field => string.Equals(field.Name, name, StringComparison.Ordinal));
}

public static class PlatformEmailAccountDefinitions
{
    public const string Campaigns = "campaigns";
    public const string Smtp2GoWebhook = "smtp2go-webhook";
    public const int MaxValueLength = 500;
    public const int MinWebhookSecretLength = 16;
    private const int MaxEmailsPerMinute = 100_000;

    public static IReadOnlyList<PlatformEmailAccountDefinition> All { get; } =
    [
        new(
            Campaigns,
            [
                new(
                    PlatformEmailAccountFields.Transport,
                    false,
                    true,
                    value => value is CampaignEmailTransports.Smtp or CampaignEmailTransports.Api
                ),
                new(
                    PlatformEmailAccountFields.Host,
                    false,
                    true,
                    OutboundHostGuard.IsAllowedHostName,
                    CampaignEmailTransports.Smtp
                ),
                new(
                    PlatformEmailAccountFields.Port,
                    false,
                    true,
                    value => IsNumber(value, 1, 65535),
                    CampaignEmailTransports.Smtp
                ),
                new(
                    PlatformEmailAccountFields.UseTls,
                    false,
                    true,
                    value => value is "true" or "false",
                    CampaignEmailTransports.Smtp
                ),
                new(PlatformEmailAccountFields.Username, false, true, IsText, CampaignEmailTransports.Smtp),
                new(PlatformEmailAccountFields.Password, true, true, IsText, CampaignEmailTransports.Smtp),
                new(PlatformEmailAccountFields.ApiKey, true, true, IsToken, CampaignEmailTransports.Api),
                new(PlatformEmailAccountFields.FromAddress, false, true, IsEmail),
                new(PlatformEmailAccountFields.FromName, false, false, value => value.Length <= 100 && IsText(value)),
                // 0 = sin tope.
                new(
                    PlatformEmailAccountFields.MaxPerMinute,
                    false,
                    false,
                    value => IsNumber(value, 0, MaxEmailsPerMinute)
                ),
            ]
        ),
        // Aparte de la cuenta de campañas: el mismo webhook recibe también los avisos del correo del sistema.
        new(
            Smtp2GoWebhook,
            [
                new(
                    PlatformEmailAccountFields.WebhookSecret,
                    true,
                    true,
                    value => value.Length >= MinWebhookSecretLength && IsToken(value),
                    Rotates: true
                ),
            ]
        ),
    ];

    public static PlatformEmailAccountDefinition? For(string code) =>
        All.FirstOrDefault(definition => definition.Code == code);

    // Viaja en una cabecera HTTP: solo ASCII visible.
    private static bool IsToken(string value) => value.All(c => c is > ' ' and <= '~');

    private static bool IsText(string value) => !value.Any(char.IsControl);

    private static bool IsNumber(string value, int min, int max) =>
        int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var number)
        && number >= min
        && number <= max;

    private static bool IsEmail(string value) =>
        IsText(value) && MailAddress.TryCreate(value, out var parsed) && parsed.Address == value;
}

public static class PlatformEmailAccountErrors
{
    public static readonly Error NotSupported = new(
        "EmailAccount.NotSupported",
        "This email account can't be configured from the console."
    );

    public static readonly Error ActorRequired = new("EmailAccount.ActorRequired", "Actor user id is required.");

    public static readonly Error ProviderUnreachable = new(
        "EmailAccount.Unreachable",
        "The provider couldn't be reached to check the credentials. Nothing was saved; try again."
    );

    public static readonly Error PasswordRequired = new(
        "EmailAccount.PasswordRequired",
        "Type the password again to change the server."
    );

    public static Error CredentialsRejected(string? field) =>
        new(
            "EmailAccount.CredentialsRejected",
            field is null
                ? "The provider rejected these credentials. Nothing was saved."
                : $"The provider rejected the value of '{field}'. Nothing was saved."
        );

    public static Error UnknownField(string name) =>
        new(
            "EmailAccount.UnknownField",
            $"The field '{(name.Length <= 40 ? name : name[..40])}' doesn't exist for this account."
        );

    public static Error FieldRequired(string name) =>
        new("EmailAccount.FieldRequired", $"The field '{name}' is required.");

    // Nunca repite el valor: puede ser una llave real.
    public static Error FieldInvalid(string name) =>
        new("EmailAccount.FieldInvalid", $"The value of '{name}' doesn't have the expected format.");
}
