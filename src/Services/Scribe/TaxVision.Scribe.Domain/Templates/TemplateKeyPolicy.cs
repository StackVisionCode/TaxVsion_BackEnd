using TaxVision.Scribe.Domain.ValueObjects;

namespace TaxVision.Scribe.Domain.Templates;

/// <summary>
/// Qué claves puede sustituir una oficina (SCR-SEC-01). Negación por defecto: una clave fuera del catálogo, o
/// dentro sin <c>Overridable</c>, se renderiza siempre con la plantilla de sistema.
/// </summary>
public sealed class TemplateKeyPolicy
{
    private static readonly IReadOnlySet<string> NoVariables = new HashSet<string>();

    private readonly Dictionary<string, (bool Overridable, IReadOnlySet<string> Variables)> _keys = new(
        StringComparer.Ordinal
    );

    private readonly Dictionary<string, SenderPolicy> _senderPolicies = new(StringComparer.Ordinal);

    public TemplateKeyPolicy(IEnumerable<TemplateKeyDefinition> definitions)
    {
        foreach (var definition in definitions)
        {
            var key = definition.TemplateKey.Trim().ToLowerInvariant();
            var variables = new HashSet<string>(definition.VariableNames, StringComparer.OrdinalIgnoreCase);
            // Una clave repetida queda sustituible solo si todas sus definiciones lo dicen.
            if (_keys.TryGetValue(key, out var existing))
            {
                variables.UnionWith(existing.Variables);
                _keys[key] = (existing.Overridable && definition.Overridable, variables);
            }
            else
                _keys[key] = (definition.Overridable, variables);
            AddSenderPolicy(key, definition.SenderPolicy);
        }
    }

    public bool IsKnown(TemplateKey templateKey) => _keys.ContainsKey(templateKey.Value);

    public bool CanTenantOverride(TemplateKey templateKey) =>
        _keys.TryGetValue(templateKey.Value, out var entry) && entry.Overridable;

    /// <summary>Política de remitente declarada en el catálogo; null si la clave no la declara o no existe.</summary>
    public SenderPolicy? SenderPolicyFor(TemplateKey templateKey) =>
        _senderPolicies.TryGetValue(templateKey.Value, out var policy) ? policy : null;

    // Con dos definiciones de la misma clave gana la más estricta (SystemOnly antes que SystemBranded).
    private void AddSenderPolicy(string key, SenderPolicy? policy)
    {
        if (policy is not { } declared)
            return;
        _senderPolicies[key] =
            _senderPolicies.TryGetValue(key, out var existing) && existing < declared ? existing : declared;
    }

    /// <summary>Variables que declara la plantilla de sistema; vacío si la clave no está en el catálogo.</summary>
    public IReadOnlySet<string> SystemVariables(TemplateKey templateKey) =>
        _keys.TryGetValue(templateKey.Value, out var entry) ? entry.Variables : NoVariables;
}
