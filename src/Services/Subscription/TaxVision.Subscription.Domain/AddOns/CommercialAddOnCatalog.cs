using System.Globalization;
using TaxVision.Subscription.Domain.Entitlements;

namespace TaxVision.Subscription.Domain.AddOns;

/// <summary>
/// Add-ons comerciales nuevos con precio aprobado (COM-014, COM-014b; 2026-11-30). La revisión del catálogo los crea
/// y los publica al desplegar (COM-F8-PUB). Los tres de acceso móvil comparten
/// <see cref="MobileAccessMutexGroup"/>: quien quiere las dos apps compra el paquete. El portal web del cliente se vende
/// aparte desde que Starter dejó de traerlo (decisión del dueño 2026-11-30) y lo publica su propia revisión.
/// </summary>
public static class CommercialAddOnCatalog
{
    public const string MobileAccessMutexGroup = "mobile_access";
    public const string FeatureCategory = "feature";
    public const string QuotaCategory = "quota";

    public const string ExternalDrive = "addon.external_drive";
    public const string ClientMobile = "addon.access.client_mobile";
    public const string CrmMobile = "addon.access.crm_mobile";
    public const string MobileBundle = "addon.access.mobile_bundle";
    public const string SignatureRequests = "addon.signature.requests";
    public const string Recording = "addon.communication.recording";
    public const string Transcript = "addon.communication.transcript";
    public const string Mailbox = "addon.email.mailbox";
    public const string AiDocuments = "addon.financial.documents";
    public const string ClientPortal = "addon.access.client_portal";
    public const string ClientAccounts = "addon.clients.portal_access";

    /// <summary>Los que publica la revisión <c>2026-11-30-commercial-addons-published</c>.</summary>
    public static IReadOnlyList<CommercialAddOnDefinition> FirstRelease { get; } =
    [
        Feature(
            1,
            ExternalDrive,
            new Texts(
                "External Drive",
                "Save copies and backups to Google Drive, OneDrive or Dropbox.",
                "Nube externa",
                "Guarda copias y respaldos en Google Drive, OneDrive o Dropbox."
            ),
            new Prices(9m, 90m),
            mutexGroup: null,
            "feature.external_drive"
        ),
        Feature(
            2,
            ClientMobile,
            new Texts(
                "Client mobile app",
                "Your clients can use the mobile app.",
                "App móvil del cliente",
                "Tus clientes pueden usar la app móvil."
            ),
            new Prices(15m, 150m),
            MobileAccessMutexGroup,
            "access.client_mobile"
        ),
        Feature(
            3,
            CrmMobile,
            new Texts(
                "CRM mobile app",
                "Your team can use the CRM mobile app.",
                "App móvil del CRM",
                "Tu equipo puede usar la app móvil del CRM."
            ),
            new Prices(15m, 150m),
            MobileAccessMutexGroup,
            "access.crm_mobile"
        ),
        Feature(
            4,
            MobileBundle,
            new Texts(
                "Mobile apps bundle",
                "The client mobile app and the CRM mobile app.",
                "Paquete de apps móviles",
                "La app móvil del cliente y la app móvil del CRM."
            ),
            new Prices(25m, 250m),
            MobileAccessMutexGroup,
            "access.client_mobile",
            "access.crm_mobile"
        ),
        Quota(
            5,
            SignatureRequests,
            new Texts(
                "E-signature requests +50",
                "Adds 50 signature requests to each billing month.",
                "Solicitudes de firma +50",
                "Suma 50 solicitudes de firma a cada mes de facturación."
            ),
            new Prices(10m, 100m),
            "signature.requests_per_period",
            50
        ),
        Quota(
            6,
            Recording,
            new Texts(
                "Recording +300 minutes",
                "Adds 300 recording minutes to each billing month.",
                "Grabación +300 minutos",
                "Suma 300 minutos de grabación a cada mes de facturación."
            ),
            new Prices(8m, 80m),
            "communication.recording_minutes_per_period",
            300
        ),
        Quota(
            7,
            Transcript,
            new Texts(
                "Transcription +300 minutes",
                "Adds 300 transcription minutes to each billing month.",
                "Transcripción +300 minutos",
                "Suma 300 minutos de transcripción a cada mes de facturación."
            ),
            new Prices(10m, 100m),
            "communication.transcript_minutes_per_period",
            300
        ),
        Quota(
            8,
            Mailbox,
            new Texts("Extra mailbox", "Connect one more mailbox.", "Buzón extra", "Conecta un buzón más."),
            new Prices(5m, 50m),
            "email.max_connected_mailboxes",
            1
        ),
        Quota(
            9,
            AiDocuments,
            new Texts(
                "AI documents +100",
                "Adds 100 AI-analyzed documents to each billing month.",
                "Documentos con IA +100",
                "Suma 100 documentos analizados con IA a cada mes de facturación."
            ),
            new Prices(9m, 90m),
            "financial.documents_per_month",
            100
        ),
    ];

    /// <summary>El portal web del cliente, que publica la revisión <c>2026-11-30-client-portal-addon-published</c>.</summary>
    public static IReadOnlyList<CommercialAddOnDefinition> ClientPortalRelease { get; } =
    [
        Feature(
            10,
            ClientPortal,
            new Texts(
                "Client web portal",
                "Your clients can use the web portal.",
                "Portal web del cliente",
                "Tus clientes pueden usar el portal web."
            ),
            new Prices(15m, 150m),
            mutexGroup: null,
            "access.client_portal"
        ),
    ];

    /// <summary>
    /// D9 (Inv. 08, 2026-12-01): +100 clientes con acceso al portal o la app, por cantidad. Sirve con portal o app del
    /// cliente. Lo publica la revisión <c>2026-12-01-client-portal-accounts</c>.
    /// </summary>
    public static IReadOnlyList<CommercialAddOnDefinition> ClientAccountsRelease { get; } =
    [
        Quota(
            11,
            ClientAccounts,
            new Texts(
                "Clients with access +100",
                "Adds 100 clients who can use the web portal or the mobile app.",
                "Clientes con acceso +100",
                "Suma 100 clientes que pueden usar el portal web o la app móvil."
            ),
            new Prices(15m, 150m),
            "clients.max_portal_accounts",
            100
        ) with
        {
            Prerequisites = AddOnPrerequisiteSet
                .Create(allOf: null, anyOf: ["access.client_portal", "access.client_mobile"])
                .Value,
        },
    ];

    /// <summary>Todos los add-ons comerciales.</summary>
    public static IReadOnlyList<CommercialAddOnDefinition> All { get; } =
    [.. FirstRelease, .. ClientPortalRelease, .. ClientAccountsRelease];

    private sealed record Texts(string EnName, string EnDescription, string EsName, string EsDescription);

    private sealed record Prices(decimal Monthly, decimal Yearly);

    private static Guid IdOf(int number) => new($"d3000000-0000-0000-0000-{number:D12}");

    private static CommercialAddOnDefinition Feature(
        int number,
        string code,
        Texts texts,
        Prices prices,
        string? mutexGroup,
        params string[] keys
    )
    {
        var grants = new List<AddOnGrantSeed>(keys.Length);
        foreach (var key in keys)
            grants.Add(new AddOnGrantSeed(key, EntitlementValueType.Bool, true.ToString(), AddOnMergeStrategy.Or));
        return Build(number, code, FeatureCategory, texts, prices, allowMultiple: false, mutexGroup, grants);
    }

    // Cuota por cantidad: cada unidad suma su paquete.
    private static CommercialAddOnDefinition Quota(
        int number,
        string code,
        Texts texts,
        Prices prices,
        string key,
        int amount
    ) =>
        Build(
            number,
            code,
            QuotaCategory,
            texts,
            prices,
            allowMultiple: true,
            mutexGroup: null,
            [
                new AddOnGrantSeed(
                    key,
                    EntitlementValueType.Int,
                    amount.ToString(CultureInfo.InvariantCulture),
                    AddOnMergeStrategy.Sum
                ),
            ]
        );

    private static CommercialAddOnDefinition Build(
        int number,
        string code,
        string category,
        Texts texts,
        Prices prices,
        bool allowMultiple,
        string? mutexGroup,
        IReadOnlyList<AddOnGrantSeed> grants
    ) =>
        new(
            IdOf(number),
            code,
            category,
            texts.EnName,
            texts.EnDescription,
            texts.EsName,
            texts.EsDescription,
            allowMultiple,
            mutexGroup,
            prices.Monthly,
            prices.Yearly,
            grants
        );
}
