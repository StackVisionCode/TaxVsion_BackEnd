using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using BuildingBlocks.Authorization;
using Xunit;

namespace TaxVision.BuildingBlocks.Tests.Architecture;

/// <summary>
/// V2-F2-L12: toda escritura de plataforma deja registro del operador. Escanea fuentes (este proyecto no referencia
/// ninguna Api). Escritura de plataforma: acción POST/PUT/PATCH/DELETE con permiso platform.* o solo-PlatformAdmin.
/// Cuenta como registro: (A) la acción pasa <c>HttpContext.GetPlatformOperatorStamp()</c>; (B) la acción arma o
/// publica el registro ella misma; (C) el comando no lleva sello y su handler arma el registro
/// (<c>*OperatorAudit.Build*/For*/Record*</c> o <c>PlatformAuditEntry.Record</c>). Un comando con sello exige (A).
/// </summary>
public sealed class PlatformAuditCoverageFitnessTests
{
    private static readonly string[] OfficeActors = ["TenantEmployee", "TenantAdmin", "CustomerPortal"];

    private static readonly Regex HttpAttribute = new(
        @"\bHttp(Get|Post|Put|Delete|Patch|Head|Options)\b(\s*\(\s*""(?<template>[^""]*)"")?",
        RegexOptions.Compiled
    );
    private static readonly Regex WriteVerb = new(@"\bHttp(Post|Put|Patch|Delete)\b", RegexOptions.Compiled);
    private static readonly Regex RouteAttribute = new(
        @"\bRoute\s*\(\s*""(?<template>[^""]*)""",
        RegexOptions.Compiled
    );
    private static readonly Regex ActorTypeName = new(@"ActorType\.(?<name>\w+)", RegexOptions.Compiled);
    private static readonly Regex PermissionAttribute = new(
        @"\bHasPermission(ForActor)?\s*\((?<args>[^)]*)\)",
        RegexOptions.Compiled
    );
    private static readonly Regex ServiceOnlyPolicy = new(
        @"\bAuthorize\s*\(\s*Policy\s*=\s*(""ServiceOnly""|[\w\.]*\.ServiceOnly)\s*\)",
        RegexOptions.Compiled
    );
    private static readonly Regex ClassDeclaration = new(@"\bclass\s+(?<name>\w+)", RegexOptions.Compiled);
    private static readonly Regex MethodName = new(@"(?<name>\w+)\s*(<[^>()]*>)?\s*\(", RegexOptions.Compiled);

    // Admite un nivel de genéricos anidados: Change<IReadOnlyList<T>>(...).
    private static readonly Regex Call = new(
        @"\b(?<name>[A-Za-z_]\w*)\s*(<(?:[^<>()]|<[^<>()]*>)*>)?\s*\(",
        RegexOptions.Compiled
    );
    private static readonly Regex Construction = new(
        @"\bnew\s+(?<type>[A-Z]\w*)\s*(<[^<>()]*>)?\s*[({]",
        RegexOptions.Compiled
    );
    private static readonly Regex MethodDeclaration = new(
        @"^[ \t]*(?:(?:public|private|protected|internal|static|async|override|virtual|sealed|partial)\s+)+[^\r\n=;(){}]*?\b(?<name>[A-Za-z_]\w*)\s*(?:<[^<>\r\n]*>)?\s*\(",
        RegexOptions.Compiled | RegexOptions.Multiline
    );

    // (A) el sello viaja en el comando.
    private static readonly Regex StampCall = new(@"\bGetPlatformOperatorStamp\s*\(", RegexOptions.Compiled);

    // (B)/(C) arma, publica o guarda el registro del operador.
    private static readonly Regex AuditCall = new(
        @"\b\w*OperatorAudit\s*\.\s*(Build\w*|For\w*|Record\w*)\s*\(|\bPlatformAuditEntry\s*\.\s*Record\s*\(",
        RegexOptions.Compiled
    );

    // Permisos existentes que el plan v2 (§0.5) trata como de plataforma; los de solo M2M no cuentan.
    private static readonly string[] ExistingPlatformCodes =
    [
        "tenant.list.view",
        "tenant.status.change",
        "subscription.suspend",
        "subscription.reactivate",
        "subscription.renew",
        "subscription.admin.cross_tenant",
        "subscription.catalog.manage",
        "subscription.entitlements.grant_feature",
        "payment_app.admin.cross_tenant",
        "payment_app.saas_payment.refund",
        "payment_client.admin.cross_tenant",
        "codes.code.read",
        "codes.code.manage",
        "codes.redemption.read",
        "codes.code.activate",
        "codes.code.revoke",
        "referrals.admin.code.manage",
        "referrals.program.manage",
        "referrals.reward.manage",
        "growth.admin.cross_tenant",
        "communication.support.agent",
        "communication.platform.manage",
        "communication.constraints.manage",
        "communication.platform.analytics.read",
        "signature.constraints.manage",
        "cloudstorage.upload_policy.manage",
        "cloudstorage.moderation.manage",
        "cloudstorage.moderation.block",
        "cloudstorage.dmca.manage",
        "tasks.forms.platform.manage",
        "tasks.forms.library.manage",
        "scribe.event_mappings.write",
    ];

    // Escrituras de plataforma sin registro hoy → lote que las cubre.
    private static readonly Dictionary<string, string> KnownDebt = new(StringComparer.Ordinal);

    // Escrituras que no registran por diseño → motivo.
    private const string OwnSession =
        "V2-F4-L01: el operador actúa sobre su propia sesión de consola; Auth lo registra en su auditoría (MfaEnabled, SessionRevoked).";

    private const string Preview =
        "Vista previa: POST que solo ejecuta una consulta sin guardar; la acción confirmada sí registra.";

    private static readonly Dictionary<string, string> NotAuditedByDesign = new(StringComparer.Ordinal)
    {
        ["Subscription/AddOnsAdminController.cs::PreviewPrices"] = Preview,
        ["Subscription/CapabilitiesAdminController.cs::Preview"] = Preview,
        ["Subscription/AdminPlanChangeController.cs::Preview"] = Preview,
        ["Subscription/AddOnsAdminController.cs::PreviewWithdraw"] = Preview,
        ["Subscription/DefaultRateLimitProfileAdminController.cs::Preview"] = Preview,
        ["Subscription/PlanRateLimitsAdminController.cs::Preview"] = Preview,
        ["Subscription/PlansAdminController.cs::PreviewArchive"] = Preview,
        ["Subscription/PlansAdminController.cs::PreviewDeprecate"] = Preview,
        ["Subscription/PlansAdminController.cs::PreviewPrices"] = Preview,
        ["Subscription/PlansAdminController.cs::PreviewPublishVersion"] = Preview,
        ["Subscription/PlansAdminController.cs::PreviewWithdrawFromSale"] = Preview,
        ["Subscription/PriceMigrationsAdminController.cs::PreviewAddOn"] = Preview,
        ["Subscription/PriceMigrationsAdminController.cs::PreviewSeat"] = Preview,
        ["Subscription/SeatsAdminController.cs::PreviewPrices"] = Preview,
        ["Subscription/SubscriberMigrationsAdminController.cs::Preview"] = Preview,
        ["Calendar/PlatformBookingPagesController.cs::PreviewHandover"] = Preview,
        ["Auth/PlatformLegalController.cs::Preview"] = Preview,
        ["Auth/PlatformConsoleAuthController.cs::EnrollMfa"] = OwnSession,
        ["Auth/PlatformConsoleAuthController.cs::Logout"] = OwnSession,
    };

    private readonly Dictionary<string, ServiceSources> _services = new(StringComparer.Ordinal);

    [Fact]
    public void Every_platform_write_records_operator_audit()
    {
        var platformCodes = PlatformPermissionReferences();
        var writes = new Dictionary<string, bool>(StringComparer.Ordinal);

        foreach (var controller in Controllers())
        foreach (var action in controller.Actions)
        {
            if (!WriteVerb.IsMatch(action.Attributes) || !IsPlatformAction(controller, action, platformCodes))
                continue;

            var key = $"{controller.Key}::{action.Name}";
            var covered = RecordsAudit(controller, action);
            // Sobrecargas con el mismo nombre: basta una sin registro para contar como deuda.
            writes[key] = writes.TryGetValue(key, out var previous) ? previous && covered : covered;
        }

        var violations = writes.Where(w => !w.Value).Select(w => w.Key).ToHashSet(StringComparer.Ordinal);
        var unexpected = violations
            .Where(v => !KnownDebt.ContainsKey(v) && !NotAuditedByDesign.ContainsKey(v))
            .Order(StringComparer.Ordinal)
            .ToList();
        var stale = KnownDebt
            .Keys.Concat(NotAuditedByDesign.Keys)
            .Where(k => !violations.Contains(k))
            .Order(StringComparer.Ordinal)
            .ToList();

        Assert.True(
            unexpected.Count == 0 && stale.Count == 0,
            $"Escrituras de plataforma: {writes.Count}; con registro: {writes.Count - violations.Count}; "
                + $"KnownDebt: {KnownDebt.Count}; NotAuditedByDesign: {NotAuditedByDesign.Count}.\n"
                + $"Escrituras de plataforma sin registro del operador ({unexpected.Count}):\n  "
                + string.Join("\n  ", unexpected)
                + $"\nEntradas de KnownDebt/NotAuditedByDesign que ya registran o ya no existen, quitarlas ({stale.Count}):\n  "
                + string.Join("\n  ", stale)
        );
    }

    // Permiso de plataforma (constante de BuildingBlocks.Authorization o literal "platform.") o actores efectivos
    // solo-PlatformAdmin. Excluye anónimas y rutas internal/* con ServiceOnly.
    private static bool IsPlatformAction(Controller controller, Action action, HashSet<string> platformCodes)
    {
        if (action.Attributes.Contains("AllowAnonymous") || controller.Attributes.Contains("AllowAnonymous"))
            return false;

        var internalServiceOnly =
            controller.Routes(action).All(IsInternal)
            && (ServiceOnlyPolicy.IsMatch(action.Attributes) || ServiceOnlyPolicy.IsMatch(controller.Attributes));
        if (internalServiceOnly)
            return false;

        var requiresPlatformPermission = PermissionAttribute
            .Matches(action.Attributes + " " + controller.Attributes)
            .Select(m => m.Groups["args"].Value)
            .Any(args => args.Contains("\"platform.", StringComparison.Ordinal) || platformCodes.Any(args.Contains));
        if (requiresPlatformPermission)
            return true;

        var actorSource = action.Attributes.Contains("AllowActorTypes(") ? action.Attributes : controller.Attributes;
        if (!actorSource.Contains("AllowActorTypes("))
            return false;
        var actors = ActorTypeName
            .Matches(Slice(actorSource, "AllowActorTypes("))
            .Select(m => m.Groups["name"].Value)
            .ToHashSet();
        return actors.Contains("PlatformAdmin") && !actors.Overlaps(OfficeActors);
    }

    private bool RecordsAudit(Controller controller, Action action)
    {
        // Otra acción del controlador no cuenta como ayudante.
        var actions = controller.Actions.Select(a => a.Name).ToHashSet(StringComparer.Ordinal);
        var body = WithHelpers(controller.File, controller.File.BodyAt(action.Offset), actions);
        if (StampCall.IsMatch(body) || AuditCall.IsMatch(body))
            return true;

        var service = Service(controller.Service);
        var types = Construction.Matches(body).Select(m => m.Groups["type"].Value).Distinct().ToList();
        // Un comando con sello depende de que la acción lo pase: sin (A) no hay registro.
        if (types.Any(service.CarriesStamp))
            return false;
        return types.Any(service.HandlerRecordsAudit);
    }

    // Cuerpo más el de los métodos del mismo archivo que llama, de forma transitiva.
    private static string WithHelpers(SourceFile file, string body, HashSet<string>? skipped = null)
    {
        var visited = new HashSet<string>(skipped ?? [], StringComparer.Ordinal);
        var all = new StringBuilder(body);
        var pending = new Queue<string>([body]);

        while (pending.Count > 0)
        {
            foreach (Match call in Call.Matches(pending.Dequeue()))
            {
                var name = call.Groups["name"].Value;
                if (!visited.Add(name) || !file.Methods.TryGetValue(name, out var bodies))
                    continue;
                foreach (var helper in bodies)
                {
                    all.Append('\n').Append(helper);
                    pending.Enqueue(helper);
                }
            }
        }

        return all.ToString();
    }

    private ServiceSources Service(string name)
    {
        if (!_services.TryGetValue(name, out var service))
        {
            service = new ServiceSources(Path.Combine(ServicesRoot(), name));
            _services[name] = service;
        }
        return service;
    }

    // Referencias "Clase.Constante" con valor platform.* o de la tabla de existentes (BuildingBlocks.Authorization).
    private static HashSet<string> PlatformPermissionReferences()
    {
        var constants = typeof(PlatformPermissions)
            .Assembly.GetTypes()
            .SelectMany(t =>
                t.GetFields(BindingFlags.Public | BindingFlags.Static)
                    .Where(f => f.IsLiteral && f.GetRawConstantValue() is string)
                    .Select(f => (Reference: $"{t.Name}.{f.Name}", Code: (string)f.GetRawConstantValue()!))
            )
            .ToList();

        // Un código de la tabla que ya no existe deja la regla ciega: mejor fallar.
        var missing = ExistingPlatformCodes.Where(c => constants.All(k => k.Code != c)).ToList();
        Assert.True(missing.Count == 0, "Códigos de §0.5 sin constante: " + string.Join(", ", missing));

        return constants
            .Where(k =>
                k.Code.StartsWith("platform.", StringComparison.Ordinal) || ExistingPlatformCodes.Contains(k.Code)
            )
            .Select(k => k.Reference)
            .ToHashSet(StringComparer.Ordinal);
    }

    private static bool IsInternal(string route) =>
        route.TrimStart('~', '/').StartsWith("internal/", StringComparison.OrdinalIgnoreCase)
        || route.TrimStart('~', '/').Equals("internal", StringComparison.OrdinalIgnoreCase);

    // Recorta el texto desde el atributo hasta su paréntesis de cierre.
    private static string Slice(string text, string marker)
    {
        var start = text.IndexOf(marker, StringComparison.Ordinal);
        var end = text.IndexOf(')', start);
        return end < 0 ? text[start..] : text[start..(end + 1)];
    }

    private sealed record Action(string Name, string Attributes, int Offset);

    private sealed class Controller(SourceFile file, string service, string name, string attributes)
    {
        public SourceFile File { get; } = file;
        public string Service { get; } = service;
        public string Key { get; } = $"{service}/{Path.GetFileName(file.Path)}";
        public string Name { get; } = name;
        public string Attributes { get; } = attributes;
        public List<Action> Actions { get; } = [];

        public List<string> Routes(Action action)
        {
            var classRoutes = RouteAttribute
                .Matches(Attributes)
                .Select(m => m.Groups["template"].Value)
                .DefaultIfEmpty("")
                .ToList();
            var templates = HttpAttribute
                .Matches(action.Attributes)
                .Select(m => m.Groups["template"].Value)
                .Concat(RouteAttribute.Matches(action.Attributes).Select(m => m.Groups["template"].Value))
                .DefaultIfEmpty("");

            var routes = new List<string>();
            foreach (var template in templates)
            {
                if (template.StartsWith('~') || template.StartsWith('/'))
                    routes.Add(template.TrimStart('~', '/'));
                else
                    routes.AddRange(
                        classRoutes.Select(c => string.Join('/', new[] { c, template }.Where(p => p != "")))
                    );
            }
            return routes;
        }
    }

    // Handlers y comandos de un servicio, leídos una sola vez.
    private sealed class ServiceSources(string root)
    {
        private readonly Lazy<List<SourceFile>> _files = new(() =>
            SourceFiles(root).Where(f => !IsController(f)).Select(f => new SourceFile(f)).ToList()
        );

        public bool CarriesStamp(string type)
        {
            var declaration = new Regex($@"\b(record|class|struct)\s+{type}\b");
            return _files
                .Value.Where(f => f.Masked.Contains(type, StringComparison.Ordinal))
                .Any(f =>
                    declaration
                        .Matches(f.Masked)
                        .Any(m => f.BodyAt(m.Index, declaration: true).Contains("PlatformOperatorStamp"))
                );
        }

        public bool HandlerRecordsAudit(string type)
        {
            var handler = new Regex(
                $@"\b(Handle|HandleAsync|Consume|ConsumeAsync)\s*\(\s*(this\s+)?([\w.]+\.)?{type}\s+\w+"
            );
            return _files
                .Value.Where(f => f.Masked.Contains(type, StringComparison.Ordinal))
                .Any(f => handler.Matches(f.Masked).Any(m => AuditCall.IsMatch(WithHelpers(f, f.BodyAt(m.Index)))));
        }
    }

    // Archivo sin comentarios; Masked además vacía el contenido de las cadenas (mismas posiciones).
    private sealed class SourceFile
    {
        private Dictionary<string, List<string>>? _methods;

        public SourceFile(string path)
        {
            Path = path;
            (Text, Masked) = Clean(File.ReadAllText(path));
        }

        public string Path { get; }
        public string Text { get; }
        public string Masked { get; }

        public Dictionary<string, List<string>> Methods =>
            _methods ??= MethodDeclaration
                .Matches(Masked)
                .GroupBy(m => m.Groups["name"].Value, StringComparer.Ordinal)
                .ToDictionary(g => g.Key, g => g.Select(m => BodyAt(m.Groups["name"].Index)).ToList());

        // Desde el nombre: salta la lista de parámetros y devuelve el bloque { } o la expresión => hasta ';'.
        // Con declaration también devuelve los parámetros (records posicionales).
        public string BodyAt(int index, bool declaration = false)
        {
            var open = Masked.IndexOfAny(['(', '{', ';'], index);
            if (open < 0)
                return "";
            var start = open;
            var i = open;
            if (Masked[i] == '(')
                i = Close(i) + 1;

            for (; i < Masked.Length; i++)
            {
                var c = Masked[i];
                if (c == '{')
                    return Masked[(declaration ? start : i)..(Close(i) + 1)];
                if (c == '=' && i + 1 < Masked.Length && Masked[i + 1] == '>')
                {
                    var end = i + 2;
                    var depth = 0;
                    for (; end < Masked.Length; end++)
                    {
                        var e = Masked[end];
                        if (e is '(' or '{' or '[')
                            depth++;
                        else if (e is ')' or '}' or ']')
                            depth--;
                        else if (e == ';' && depth == 0)
                            break;
                    }
                    return Masked[(declaration ? start : i)..Math.Min(end + 1, Masked.Length)];
                }
                if (c == ';')
                    return declaration ? Masked[start..(i + 1)] : "";
                if (c == '(')
                    i = Close(i);
            }
            return "";
        }

        private int Close(int open)
        {
            var (o, c) = Masked[open] == '(' ? ('(', ')') : ('{', '}');
            var depth = 0;
            for (var i = open; i < Masked.Length; i++)
            {
                if (Masked[i] == o)
                    depth++;
                else if (Masked[i] == c && --depth == 0)
                    return i;
            }
            return Masked.Length - 1;
        }

        // Quita comentarios (conserva saltos de línea) y, en Masked, el contenido de cadenas y caracteres.
        private static (string Text, string Masked) Clean(string source)
        {
            var text = new StringBuilder(source.Length);
            var masked = new StringBuilder(source.Length);
            var i = 0;

            void Keep(char c, bool mask)
            {
                text.Append(c);
                masked.Append(mask && c != '\n' ? ' ' : c);
            }

            while (i < source.Length)
            {
                var c = source[i];
                var next = i + 1 < source.Length ? source[i + 1] : '\0';

                if (c == '/' && next == '/')
                {
                    while (i < source.Length && source[i] != '\n')
                        i++;
                }
                else if (c == '/' && next == '*')
                {
                    var end = source.IndexOf("*/", i + 2, StringComparison.Ordinal);
                    end = end < 0 ? source.Length : end + 2;
                    for (; i < end; i++)
                        if (source[i] == '\n')
                            Keep('\n', false);
                }
                else if (c == '"' && source.AsSpan(i).StartsWith("\"\"\""))
                {
                    var end = source.IndexOf("\"\"\"", i + 3, StringComparison.Ordinal);
                    end = end < 0 ? source.Length : end + 3;
                    for (; i < end; i++)
                        Keep(source[i], source[i] != '"');
                }
                else if (c == '"' || ((c == '@' || c == '$') && next is '"' or '@' or '$'))
                {
                    var verbatim = false;
                    while (i < source.Length && source[i] != '"')
                    {
                        verbatim |= source[i] == '@';
                        Keep(source[i++], false);
                    }
                    Keep(source[i++], false);
                    while (i < source.Length)
                    {
                        var s = source[i];
                        if (!verbatim && s == '\\' && i + 1 < source.Length)
                        {
                            Keep(s, true);
                            Keep(source[i + 1], true);
                            i += 2;
                            continue;
                        }
                        if (s == '"' && verbatim && i + 1 < source.Length && source[i + 1] == '"')
                        {
                            Keep(s, true);
                            Keep(s, true);
                            i += 2;
                            continue;
                        }
                        if (s == '"' || (!verbatim && s == '\n'))
                            break;
                        Keep(s, true);
                        i++;
                    }
                    if (i < source.Length)
                        Keep(source[i++], false);
                }
                else if (c == '\'' && i + 2 < source.Length)
                {
                    var end = source.IndexOf('\'', next == '\\' ? i + 3 : i + 2);
                    if (end < 0 || end - i > 8)
                    {
                        Keep(c, false);
                        i++;
                        continue;
                    }
                    Keep(c, false);
                    for (i++; i < end; i++)
                        Keep(source[i], true);
                    Keep(source[i++], false);
                }
                else
                {
                    Keep(c, false);
                    i++;
                }
            }

            return (text.ToString(), masked.ToString());
        }
    }

    private static List<Controller> Controllers()
    {
        var root = ServicesRoot();
        return SourceFiles(root)
            .Where(f => IsController(f) && f.EndsWith("Controller.cs", StringComparison.Ordinal))
            .SelectMany(f =>
                Parse(new SourceFile(f), Path.GetRelativePath(root, f).Split(Path.DirectorySeparatorChar)[0])
            )
            .ToList();
    }

    // Une los atributos de varias líneas y los asigna a la clase o al método que sigue.
    private static IEnumerable<Controller> Parse(SourceFile file, string service)
    {
        var controllers = new List<Controller>();
        Controller? current = null;
        var pending = new StringBuilder();
        var depth = 0;
        var offset = 0;

        foreach (var raw in file.Text.Split('\n'))
        {
            var lineOffset = offset;
            offset += raw.Length + 1;
            var line = raw.Trim();
            if (line.Length == 0)
                continue;

            if (depth > 0 || line.StartsWith('['))
            {
                pending.Append(' ').Append(line);
                depth += BracketBalance(line);
                continue;
            }

            var classMatch = ClassDeclaration.Match(line);
            if (classMatch.Success)
            {
                var name = classMatch.Groups["name"].Value;
                if (name.EndsWith("Controller", StringComparison.Ordinal))
                {
                    current = new Controller(file, service, name, pending.ToString());
                    controllers.Add(current);
                }
            }
            else if (current is not null && pending.Length > 0 && HttpAttribute.IsMatch(pending.ToString()))
            {
                var method = MethodName.Match(line);
                if (method.Success)
                    current.Actions.Add(
                        new Action(
                            method.Groups["name"].Value,
                            pending.ToString(),
                            lineOffset + raw.IndexOf(line, StringComparison.Ordinal) + method.Groups["name"].Index
                        )
                    );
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

    private static bool IsController(string file) =>
        file.Contains(
            $"{Path.DirectorySeparatorChar}Controllers{Path.DirectorySeparatorChar}",
            StringComparison.Ordinal
        );

    private static IEnumerable<string> SourceFiles(string root)
    {
        var sep = Path.DirectorySeparatorChar;
        string[] skipped = ["bin", "obj", "node_modules", "Generated", "Migrations"];
        return Directory
            .EnumerateFiles(root, "*.cs", SearchOption.AllDirectories)
            .Where(f => !skipped.Any(s => f.Contains($"{sep}{s}{sep}", StringComparison.Ordinal)));
    }

    private static string ServicesRoot() => Path.Combine(RepoRoot().FullName, "src", "Services");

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
