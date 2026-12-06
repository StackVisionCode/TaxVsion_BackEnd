using System.Text.Json;
using System.Text.RegularExpressions;
using BuildingBlocks.Domain;
using BuildingBlocks.Platform.OperatorAudit;
using BuildingBlocks.Results;

namespace TaxVision.Auth.Domain.Platform;

/// <summary>
/// Modo del «pasa todo» de PlatformAdmin, global y por servicio (DV2-11). Una sola fila sin oficina; cada cambio lleva
/// motivo, sube la versión y deja historial. La versión ordena la difusión a la flota.
/// </summary>
public sealed partial class PlatformAuthorizationPolicy : TenantlessAggregateRoot
{
    public static readonly Guid GlobalId = new("0c6a5e2f-7b31-4d8e-a9f4-00000000a11d");

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = false };
    private readonly List<PlatformAuthorizationPolicyChange> _changes = [];

    private PlatformAuthorizationPolicy() { }

    public PlatformAuthorizationMode GlobalMode { get; private set; }

    /// <summary>Modos por servicio en JSON (servicio → modo); ver <see cref="ServiceModes"/>.</summary>
    public string ServiceModesJson { get; private set; } = "{}";

    /// <summary>Sube en cada cambio; nunca baja.</summary>
    public long Version { get; private set; }

    [UserReference(UserReferenceKind.Provenance, Note = "Operador del último cambio; vacío en la fila inicial.")]
    public Guid ChangedByUserId { get; private set; }
    public string Reason { get; private set; } = default!;
    public DateTime ChangedAtUtc { get; private set; }

    public IReadOnlyDictionary<string, PlatformAuthorizationMode> ServiceModes =>
        JsonSerializer.Deserialize<Dictionary<string, PlatformAuthorizationMode>>(ServiceModesJson, Json) ?? [];

    public IReadOnlyCollection<PlatformAuthorizationPolicyChange> Changes => _changes.AsReadOnly();

    /// <summary>Valor inicial: Enforce en todo, versión 1 (orden del dueño).</summary>
    public static PlatformAuthorizationPolicy CreateDefault(DateTime nowUtc) =>
        new()
        {
            Id = GlobalId,
            GlobalMode = PlatformAuthorizationMode.Enforce,
            Version = 1,
            ChangedByUserId = Guid.Empty,
            Reason = "Initial mode",
            ChangedAtUtc = nowUtc,
        };

    /// <summary>Cambia el modo global y por servicio. Enforce (en cualquier parte) exige un Owner activo con MFA.</summary>
    public Result Change(
        PlatformAuthorizationMode globalMode,
        IReadOnlyDictionary<string, PlatformAuthorizationMode>? serviceModes,
        string? reason,
        Guid actorUserId,
        int activeOwnersWithMfa,
        DateTime nowUtc
    )
    {
        var validReason = PlatformReason.Create(reason);
        if (validReason.IsFailure)
            return Result.Failure(validReason.Error);
        if (actorUserId == Guid.Empty)
            return Result.Failure(PlatformAuthorizationPolicyErrors.ActorRequired);

        var services = new SortedDictionary<string, PlatformAuthorizationMode>(StringComparer.Ordinal);
        foreach (var (service, mode) in serviceModes ?? new Dictionary<string, PlatformAuthorizationMode>())
        {
            if (!ServiceName().IsMatch(service ?? string.Empty))
                return Result.Failure(PlatformAuthorizationPolicyErrors.InvalidService);
            if (!Enum.IsDefined(mode))
                return Result.Failure(PlatformAuthorizationPolicyErrors.InvalidMode);
            services[service!] = mode;
        }
        if (!Enum.IsDefined(globalMode))
            return Result.Failure(PlatformAuthorizationPolicyErrors.InvalidMode);

        var servicesJson = JsonSerializer.Serialize(services, Json);
        if (globalMode == GlobalMode && servicesJson == ServiceModesJson)
            return Result.Failure(PlatformAuthorizationPolicyErrors.NoChange);

        var enforces =
            globalMode == PlatformAuthorizationMode.Enforce
            || services.Values.Any(mode => mode == PlatformAuthorizationMode.Enforce);
        if (enforces && activeOwnersWithMfa < 1)
            return Result.Failure(PlatformAuthorizationPolicyErrors.EnforceRequiresOwner);

        var before = Describe();
        GlobalMode = globalMode;
        ServiceModesJson = servicesJson;
        Version++;
        ChangedByUserId = actorUserId;
        Reason = validReason.Value.Value;
        ChangedAtUtc = nowUtc;
        _changes.Add(
            PlatformAuthorizationPolicyChange.Record(Id, Version, before, Describe(), Reason, actorUserId, nowUtc)
        );
        return Result.Success();
    }

    private string Describe() =>
        JsonSerializer.Serialize(
            new
            {
                globalMode = GlobalMode.ToString(),
                serviceModes = ServiceModes.ToDictionary(entry => entry.Key, entry => entry.Value.ToString()),
            },
            Json
        );

    [GeneratedRegex("^[A-Za-z][A-Za-z0-9.-]{0,63}$")]
    private static partial Regex ServiceName();
}
