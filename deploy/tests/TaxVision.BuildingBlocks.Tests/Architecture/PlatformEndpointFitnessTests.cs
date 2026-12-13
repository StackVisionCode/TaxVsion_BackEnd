using System.Text;
using System.Text.RegularExpressions;
using Xunit;

namespace TaxVision.BuildingBlocks.Tests.Architecture;

/// <summary>
/// Endpoints de plataforma con permiso propio, rutas internal/* con ServiceOnly y rutas de oficina
/// sin tenant por parámetro. Escanea fuentes porque este proyecto no referencia ninguna Api.
/// La deuda de hoy vive en KnownDebt; sobra una entrada o aparece una violación nueva → rojo.
/// </summary>
public sealed class PlatformEndpointFitnessTests
{
    private static readonly string[] OfficeActors = ["TenantEmployee", "TenantAdmin", "CustomerPortal"];

    private static readonly Regex HttpAttribute = new(
        @"\bHttp(Get|Post|Put|Delete|Patch|Head|Options)\b(\s*\(\s*""(?<template>[^""]*)"")?",
        RegexOptions.Compiled
    );
    private static readonly Regex RouteAttribute = new(
        @"\bRoute\s*\(\s*""(?<template>[^""]*)""",
        RegexOptions.Compiled
    );
    private static readonly Regex ActorTypeName = new(@"ActorType\.(?<name>\w+)", RegexOptions.Compiled);
    private static readonly Regex ServiceOnlyPolicy = new(
        @"\bAuthorize\s*\(\s*Policy\s*=\s*(""ServiceOnly""|[\w\.]*\.ServiceOnly)\s*\)",
        RegexOptions.Compiled
    );
    private static readonly Regex ClassDeclaration = new(@"\bclass\s+(?<name>\w+)", RegexOptions.Compiled);
    private static readonly Regex MethodName = new(@"(?<name>\w+)\s*(<[^>()]*>)?\s*\(", RegexOptions.Compiled);

    // Regla 1: acción solo-PlatformAdmin sin permiso propio → lote que la arregla.
    private static readonly Dictionary<string, string> PlatformPermissionDebt = new(StringComparer.Ordinal) { };

    // Regla 1, excepción permanente: el operador actúa sobre sí mismo, sin permiso (V2-F3-L06).
    private static readonly HashSet<string> PlatformPermissionExceptions = new(StringComparer.Ordinal)
    {
        // Leer el aviso §7216 vigente y firmarlo: todo operador, también con el token «solo aviso».
        "Auth/PlatformAttestationsController.cs::GetCurrent",
        "Auth/PlatformAttestationsController.cs::SignCurrent",
        // V2-F4-L01: el operador enrola su autenticador y cierra su sesión de consola, también con el token de enrolamiento.
        "Auth/PlatformConsoleAuthController.cs::EnrollMfa",
        "Auth/PlatformConsoleAuthController.cs::Logout",
    };

    // Regla 2: controlador internal/* sin ServiceOnly → lote que lo arregla.
    private static readonly Dictionary<string, string> InternalServiceOnlyDebt = new(StringComparer.Ordinal) { };

    // Regla 3: controlador de oficina que acepta el tenant por parámetro → lote que lo arregla.
    private static readonly Dictionary<string, string> TenantParameterDebt = new(StringComparer.Ordinal) { };

    private static readonly HashSet<string> InternalServiceOnlyExceptions = new(StringComparer.Ordinal)
    {
        // Actúa en nombre del usuario por diseño (InternalWalletController.cs:22-26).
        "Wallet/InternalWalletController.cs::InternalWalletController",
        // Policy CreatePaymentLinksService: actor_type=Service más scope, más estricta que ServiceOnly.
        "PaymentClient/InternalPayablesController.cs::InternalPayablesController",
    };

    // V2-F9-L02 (OWASP API9, inventario): toda acción anónima de los servicios .NET. Una nueva o una que desaparece → rojo.
    // «*» = el controlador entero es anónimo. Cada una se justifica en 05_REVISION_PREPRODUCCION.md.
    private static readonly HashSet<string> AnonymousInventory = new(StringComparer.Ordinal)
    {
        // Auth: login, sesión, MFA, recuperación e invitaciones (protegidos por credencial, token de un uso o cupo pre-auth).
        "Auth/AccountSessionController.cs::FromHandoff",
        "Auth/AccountSessionController.cs::FromLogin",
        "Auth/AccountSessionController.cs::Logout",
        "Auth/AccountSessionController.cs::Refresh",
        "Auth/AccountSessionController.cs::Takeover",
        "Auth/AuthController.cs::Jwks",
        "Auth/AuthController.cs::Login",
        "Auth/AuthController.cs::Refresh",
        "Auth/AuthController.cs::Revoke",
        "Auth/AuthController.cs::ServiceToken",
        "Auth/AuthController.cs::TakeoverSession",
        // Solo dice si el reto está encendido y su clave pública (SP-27).
        "Auth/BotChallengeController.cs::Get",
        "Auth/CentralLoginController.cs::DiscoverLogin",
        "Auth/CentralLoginController.cs::FromTicket",
        "Auth/CentralLoginController.cs::Handoff",
        "Auth/CredentialsController.cs::ConfirmEmailChange",
        "Auth/CredentialsController.cs::ForgotPassword",
        "Auth/CredentialsController.cs::ResetPassword",
        "Auth/CredentialsController.cs::ValidateResetToken",
        "Auth/CredentialsController.cs::ValidateResetTokenByPost",
        "Auth/CrmMobileAuthController.cs::Login",
        "Auth/CrmMobileAuthController.cs::Refresh",
        "Auth/CrmMobileAuthController.cs::Takeover",
        "Auth/InvitationsController.cs::Accept",
        "Auth/InvitationsController.cs::Validate",
        "Auth/MfaController.cs::Verify",
        "Auth/MobileAuthController.cs::Login",
        "Auth/MobileAuthController.cs::Refresh",
        "Auth/MobileAuthController.cs::Takeover",
        "Auth/PlatformConsoleAuthController.cs::Login",
        "Auth/PlatformConsoleAuthController.cs::Refresh",
        "Auth/PlatformConsoleAuthController.cs::Takeover",
        "Auth/PlatformConsoleAuthController.cs::VerifyMfa",
        "Auth/SupportMobileAuthController.cs::Login",
        "Auth/SupportMobileAuthController.cs::Refresh",
        "Auth/SupportMobileAuthController.cs::Takeover",
        "Auth/SupportMobileAuthController.cs::VerifyMfa",
        "Auth/TenantResolutionController.cs::ByEmail",
        "Auth/TenantResolutionController.cs::ByHost",
        "Auth/TermsVersionsController.cs::GetContent",
        "Auth/TermsVersionsController.cs::GetCurrent",
        // Auth: alta pública de oficinas (onboarding y pago).
        "Auth/OnboardingChallengesController.cs::Create",
        "Auth/OnboardingChallengesController.cs::Resend",
        "Auth/OnboardingChallengesController.cs::Verify",
        "Auth/OnboardingCheckoutController.cs::Cancel",
        "Auth/OnboardingCheckoutController.cs::Checkout",
        "Auth/OnboardingCheckoutController.cs::Create",
        "Auth/OnboardingCheckoutController.cs::PaymentOptions",
        "Auth/OnboardingCheckoutController.cs::PricingPreview",
        "Auth/OnboardingCheckoutController.cs::ReconcilePayment",
        "Auth/OnboardingCheckoutController.cs::ResendRegistrationEmailPublic",
        "Auth/OnboardingCheckoutController.cs::ResumeCheckout",
        "Auth/OnboardingReceiptDownloadController.cs::Download",
        "Auth/OnboardingRegistrationController.cs::Complete",
        "Auth/OnboardingRegistrationController.cs::Preview",
        "Auth/OnboardingStatusController.cs::Get",
        "Auth/OnboardingStatusController.cs::Post",
        "Auth/OnboardingSubdomainController.cs::Check",
        "Auth/SubdomainsController.cs::CheckAvailability",
        "Auth/SubdomainsController.cs::Reserve",
        // Enlaces públicos con token de un uso o firmados: reservas, RSVP, feed, firma, formularios, bajas, avatares, compartidos y el ZIP de la oficina.
        "Calendar/CalendarFeedController.cs::Download",
        "Calendar/CalendarRsvpController.cs::*",
        "Calendar/PublicBookingController.cs::*",
        "Campaigns/PublicUnsubscribeController.cs::*",
        "CloudStorage/OfficeExportDownloadController.cs::*",
        "CloudStorage/PublicAvatarsController.cs::*",
        "CloudStorage/PublicShareController.cs::*",
        "Customer/FullTaxIdExportDownloadController.cs::*",
        "Growth/PublicReferralsController.cs::*",
        "Signature/JwksController.cs::*",
        "Signature/PublicDeliveryController.cs::*",
        "Signature/PublicSignatureController.cs::*",
        "Signature/PublicVerificationController.cs::*",
        "Tasks/PublicFormSessionController.cs::*",
        "Tasks/PublicFormsController.cs::*",
        // Callbacks OAuth (state firmado) y webhooks de proveedores (firma del proveedor).
        "CloudStorage/DropboxConnectionController.cs::*",
        "CloudStorage/GoogleDriveConnectionController.cs::*",
        "CloudStorage/OneDriveConnectionController.cs::*",
        "Connectors/GmailPushWebhookController.cs::*",
        "Connectors/GraphNotificationWebhookController.cs::*",
        "Connectors/OAuthCallbackController.cs::*",
        "Notification/CampaignEmailWebhookController.cs::*",
        "PaymentApp/PayPalWebhookController.cs::*",
        "PaymentApp/StripeWebhookController.cs::*",
        "PaymentClient/PayPalWebhookController.cs::*",
        "PaymentClient/StripeConnectWebhookController.cs::*",
        "PaymentClient/StripeWebhookController.cs::*",
        "Sms/WebhooksController.cs::*",
        // Catálogo y marca públicos del landing y del login.
        "Subscription/PlansController.cs::GetPlans",
        "Subscription/PublicAddOnsController.cs::GetPublicAddOns",
        "Tenant/PublicBrandingController.cs::*",
        "Tenant/PublicPlatformSettingsController.cs::*",
    };

    [Fact]
    public void Anonymous_actions_match_the_inventory()
    {
        var found = new HashSet<string>(StringComparer.Ordinal);
        foreach (var controller in Controllers())
        {
            if (controller.Attributes.Contains("AllowAnonymous"))
            {
                found.Add($"{controller.Key}::*");
                continue;
            }
            foreach (var action in controller.Actions.Where(a => a.Attributes.Contains("AllowAnonymous")))
                found.Add($"{controller.Key}::{action.Name}");
        }

        var unexpected = found.Except(AnonymousInventory).Order(StringComparer.Ordinal).ToList();
        var stale = AnonymousInventory.Except(found).Order(StringComparer.Ordinal).ToList();
        Assert.True(
            unexpected.Count == 0 && stale.Count == 0,
            $"Acciones anónimas fuera del inventario ({unexpected.Count}):\n  "
                + string.Join("\n  ", unexpected.Select(u => $"\"{u}\","))
                + $"\nEntradas del inventario que ya no existen ({stale.Count}):\n  "
                + string.Join("\n  ", stale)
        );
    }

    [Fact]
    public void Platform_actions_declare_a_permission()
    {
        var violations = new HashSet<string>(StringComparer.Ordinal);

        foreach (var controller in Controllers())
        foreach (var action in controller.Actions)
        {
            var actorSource = action.Attributes.Contains("AllowActorTypes(")
                ? action.Attributes
                : controller.Attributes;
            if (!actorSource.Contains("AllowActorTypes("))
                continue;

            var actors = ActorTypeName
                .Matches(Slice(actorSource, "AllowActorTypes("))
                .Select(m => m.Groups["name"].Value)
                .ToHashSet();
            if (!actors.Contains("PlatformAdmin") || actors.Overlaps(OfficeActors))
                continue;

            if (action.Attributes.Contains("AllowAnonymous") || controller.Attributes.Contains("AllowAnonymous"))
                continue;

            if (DeclaresPermission(action.Attributes) || DeclaresPermission(controller.Attributes))
                continue;

            var key = $"{controller.Key}::{action.Name}";
            if (!PlatformPermissionExceptions.Contains(key))
                violations.Add(key);
        }

        AssertMatchesDebt(violations, PlatformPermissionDebt, "Acciones solo-PlatformAdmin sin [HasPermission]");
    }

    [Fact]
    public void Internal_routes_require_ServiceOnly()
    {
        var violations = new HashSet<string>(StringComparer.Ordinal);

        foreach (var controller in Controllers())
        {
            var routes = controller.EffectiveRoutes();
            if (!routes.Any(IsInternal))
                continue;

            var serviceOnly =
                ServiceOnlyPolicy.IsMatch(controller.Attributes)
                || (
                    controller.Actions.Count > 0 && controller.Actions.All(a => ServiceOnlyPolicy.IsMatch(a.Attributes))
                );
            if (serviceOnly)
                continue;

            var key = $"{controller.Key}::{controller.Name}";
            if (!InternalServiceOnlyExceptions.Contains(key))
                violations.Add(key);
        }

        AssertMatchesDebt(violations, InternalServiceOnlyDebt, "Controladores internal/* sin ServiceOnly");
    }

    [Fact]
    public void Office_routes_do_not_take_tenant_from_parameters()
    {
        var violations = new HashSet<string>(StringComparer.Ordinal);

        foreach (var controller in Controllers().Where(c => c.ResolvesTenantFromParameter))
        {
            if (ServiceOnlyPolicy.IsMatch(controller.Attributes))
                continue;

            if (controller.EffectiveRoutes().All(r => IsInternal(r) || IsPlatformRoute(r)))
                continue;

            violations.Add($"{controller.Key}::{controller.Name}");
        }

        AssertMatchesDebt(violations, TenantParameterDebt, "Controladores de oficina con TryResolveTenantId");
    }

    private static void AssertMatchesDebt(HashSet<string> violations, Dictionary<string, string> debt, string rule)
    {
        var unexpected = violations.Where(v => !debt.ContainsKey(v)).Order(StringComparer.Ordinal).ToList();
        var stale = debt.Keys.Where(k => !violations.Contains(k)).Order(StringComparer.Ordinal).ToList();

        Assert.True(
            unexpected.Count == 0 && stale.Count == 0,
            $"{rule}.\nViolaciones nuevas ({unexpected.Count}):\n  "
                + string.Join("\n  ", unexpected)
                + $"\nEntradas de KnownDebt que ya no violan, quitarlas ({stale.Count}):\n  "
                + string.Join("\n  ", stale)
        );
    }

    private static bool DeclaresPermission(string attributes) =>
        attributes.Contains("HasPermission(") || attributes.Contains("HasPermissionForActor(");

    private static bool IsInternal(string route) =>
        route.TrimStart('~', '/').StartsWith("internal/", StringComparison.OrdinalIgnoreCase)
        || route.TrimStart('~', '/').Equals("internal", StringComparison.OrdinalIgnoreCase);

    private static bool IsPlatformRoute(string route) =>
        route
            .Split('/', StringSplitOptions.RemoveEmptyEntries)
            .Any(s =>
                s.Equals("admin", StringComparison.OrdinalIgnoreCase)
                || s.Equals("platform", StringComparison.OrdinalIgnoreCase)
            );

    // Recorta el texto desde el atributo hasta su paréntesis de cierre.
    private static string Slice(string text, string marker)
    {
        var start = text.IndexOf(marker, StringComparison.Ordinal);
        var end = text.IndexOf(')', start);
        return end < 0 ? text[start..] : text[start..(end + 1)];
    }

    private sealed record Action(string Name, string Attributes);

    private sealed class Controller(string key, string name, string attributes)
    {
        public string Key { get; } = key;
        public string Name { get; } = name;
        public string Attributes { get; } = attributes;
        public List<Action> Actions { get; } = [];
        public bool ResolvesTenantFromParameter { get; set; }

        public List<string> EffectiveRoutes()
        {
            var classRoutes = RouteAttribute
                .Matches(Attributes)
                .Select(m => m.Groups["template"].Value)
                .DefaultIfEmpty("")
                .ToList();
            var routes = new List<string>();

            foreach (var action in Actions)
            {
                var templates = HttpAttribute
                    .Matches(action.Attributes)
                    .Select(m => m.Groups["template"].Value)
                    .Concat(RouteAttribute.Matches(action.Attributes).Select(m => m.Groups["template"].Value))
                    .DefaultIfEmpty("");

                foreach (var template in templates)
                {
                    if (template.StartsWith('~') || template.StartsWith('/'))
                        routes.Add(template.TrimStart('~', '/'));
                    else
                        routes.AddRange(
                            classRoutes.Select(c => string.Join('/', new[] { c, template }.Where(p => p != "")))
                        );
                }
            }

            if (Actions.Count == 0)
                routes.AddRange(classRoutes);

            return routes;
        }
    }

    private static List<Controller> Controllers()
    {
        var root = Path.Combine(RepoRoot().FullName, "src", "Services");
        var sep = Path.DirectorySeparatorChar;

        return Directory
            .EnumerateFiles(root, "*Controller.cs", SearchOption.AllDirectories)
            .Where(f =>
                f.Contains($"{sep}Controllers{sep}", StringComparison.Ordinal)
                && !f.Contains($"{sep}bin{sep}", StringComparison.Ordinal)
                && !f.Contains($"{sep}obj{sep}", StringComparison.Ordinal)
                && !f.Contains($"{sep}node_modules{sep}", StringComparison.Ordinal)
            )
            .SelectMany(f => Parse(f, Path.GetRelativePath(root, f).Split(sep)[0]))
            .ToList();
    }

    // Une los atributos de varias líneas y los asigna a la clase o al método que sigue.
    private static IEnumerable<Controller> Parse(string file, string service)
    {
        var controllers = new List<Controller>();
        Controller? current = null;
        var pending = new StringBuilder();
        var depth = 0;

        foreach (var raw in File.ReadLines(file))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith("//", StringComparison.Ordinal))
                continue;

            if (depth > 0 || line.StartsWith('['))
            {
                pending.Append(' ').Append(line);
                depth += BracketBalance(line);
                continue;
            }

            if (current is not null && line.Contains("TryResolveTenantId(", StringComparison.Ordinal))
                current.ResolvesTenantFromParameter = true;

            var classMatch = ClassDeclaration.Match(line);
            if (classMatch.Success)
            {
                var name = classMatch.Groups["name"].Value;
                if (name.EndsWith("Controller", StringComparison.Ordinal))
                {
                    current = new Controller($"{service}/{Path.GetFileName(file)}", name, pending.ToString());
                    controllers.Add(current);
                }
            }
            else if (current is not null && pending.Length > 0 && HttpAttribute.IsMatch(pending.ToString()))
            {
                var method = MethodName.Match(line);
                if (method.Success)
                    current.Actions.Add(new Action(method.Groups["name"].Value, pending.ToString()));
            }

            pending.Clear();
        }

        return controllers;
    }

    // Balance de corchetes fuera de cadenas, para atributos en varias líneas.
    private static int BracketBalance(string line)
    {
        var balance = 0;
        var inString = false;
        for (var i = 0; i < line.Length; i++)
        {
            var c = line[i];
            if (c == '"' && (i == 0 || line[i - 1] != '\\'))
                inString = !inString;
            else if (!inString && c == '[')
                balance++;
            else if (!inString && c == ']')
                balance--;
        }
        return balance;
    }

    private static DirectoryInfo RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "TaxVision.slnx")))
            dir = dir.Parent;

        return dir
            ?? throw new InvalidOperationException(
                "Could not locate the repo root (TaxVision.slnx) from the test output directory."
            );
    }
}
