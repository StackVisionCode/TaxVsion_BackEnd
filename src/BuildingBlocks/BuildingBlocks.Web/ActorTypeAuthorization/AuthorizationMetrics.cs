using System.Diagnostics.Metrics;

namespace BuildingBlocks.Web.ActorTypeAuthorization;

/// <summary>
/// RBAC Fase 10 (RBAC_Hardening_Plan.md) — observabilidad del pipeline de autorización.
/// Meter compartido por los 14 servicios (registrado incondicionalmente en
/// <c>OpenTelemetryRegistration.AddTaxVisionOpenTelemetry</c>, ya que Layer 1/2 corren siempre).
/// No se etiqueta "service" acá — ya lo aporta el resource attribute <c>service.name</c> que cada
/// servicio setea vía <c>ConfigureResource(...AddService(serviceName))</c>. Nunca agregar tenantId,
/// userId ni ningún identificador personal como tag (cardinalidad + dato sensible).
/// </summary>
public sealed class AuthorizationMetrics : IDisposable
{
    public const string MeterName = "TaxVision.Authorization";

    private readonly Meter _meter = new(MeterName);
    private readonly Counter<int> _decisions;
    private readonly Counter<int> _sessionDenylistUnavailable;
    private readonly Counter<int> _moduleDecisions;
    private readonly Counter<int> _denials;
    private readonly Counter<int> _tokenStale;

    public AuthorizationMetrics()
    {
        _decisions = _meter.CreateCounter<int>(
            "authz.decision",
            description: "Authorization decisions by layer and result"
        );
        _sessionDenylistUnavailable = _meter.CreateCounter<int>(
            "authz.session_denylist_unavailable",
            description: "Session denylist checks that could not be resolved (store unavailable)"
        );
        _moduleDecisions = _meter.CreateCounter<int>(
            "authz.module_decision",
            description: "Entitlement/module gate decisions (Phase 1 log-only) by module and result"
        );
        _denials = _meter.CreateCounter<int>("authz.denial", description: "Authorization denials by reason");
        _tokenStale = _meter.CreateCounter<int>(
            "authz.token_stale",
            description: "Requests rejected because the token's perm_v is older than the local projection"
        );
    }

    /// <summary>
    /// Por qué se denegó, en el vocabulario cerrado de <see cref="AuthorizationDenialReasons"/>. El
    /// tag <c>layer</c> de <see cref="RecordDecision"/> no alcanza: no distingue un endpoint que no
    /// declara actor type (bug del backend) de un actor no permitido, ni ve la superficie ni el módulo.
    /// Cardinalidad acotada (5), sin nada del usuario ni del tenant.
    /// </summary>
    public void RecordDenialReason(string reason) =>
        _denials.Add(1, new KeyValuePair<string, object?>("reason", reason));

    /// <summary>
    /// El token trae un `perm_v` mas viejo que la proyección: al usuario le cambiaron los permisos y
    /// su access token todavia no lo refleja. Se responde 401 para que el frontend refresque. Un pico
    /// sostenido significa que algun cliente NO esta refrescando y sus usuarios ven 401 en bucle.
    /// </summary>
    public void RecordTokenStale() => _tokenStale.Add(1);

    /// <param name="layer">"1" (HasPermission), "2" (AllowActorTypes) o "3b" (resource ownership).</param>
    /// <summary>V2-F1-L14: el operador pasó en modo Observe, pero la regla normal lo habría negado.</summary>
    public void RecordWouldDeny(string layer) =>
        _decisions.Add(
            1,
            new KeyValuePair<string, object?>("result", "would_deny"),
            new KeyValuePair<string, object?>("layer", layer)
        );

    public void RecordDecision(bool allowed, string layer) =>
        _decisions.Add(
            1,
            new KeyValuePair<string, object?>("result", allowed ? "allow" : "deny"),
            new KeyValuePair<string, object?>("layer", layer)
        );

    /// <summary>
    /// H-06 — el store de la denylist (Redis) no respondió. Antes el fail-open era invisible: no
    /// había forma de saber cuántas revocaciones se estaban ignorando durante un incidente.
    /// </summary>
    /// <param name="outcome">"fail_open" (se dejó pasar) o "fail_closed" (se respondió 503).</param>
    public void RecordSessionDenylistUnavailable(string outcome) =>
        _sessionDenylistUnavailable.Add(1, new KeyValuePair<string, object?>("outcome", outcome));

    /// <summary>
    /// Gate de módulo (Entitlements en runtime), Fase 1 en modo log-only: registra si el tenant tiene
    /// habilitado el módulo al que pertenece un permiso, SIN cambiar la decisión. Sirve para medir
    /// falsos "deny" (mapeo permiso→módulo mal, o servicios sin la proyección migrada) antes de enforzar
    /// en Fase 2. <paramref name="module"/> es de cardinalidad acotada (≈12), seguro como tag.
    /// </summary>
    public void RecordModuleDecision(bool enabled, string module) =>
        _moduleDecisions.Add(
            1,
            new KeyValuePair<string, object?>("result", enabled ? "allow" : "deny"),
            new KeyValuePair<string, object?>("module", module)
        );

    public void Dispose() => _meter.Dispose();
}
