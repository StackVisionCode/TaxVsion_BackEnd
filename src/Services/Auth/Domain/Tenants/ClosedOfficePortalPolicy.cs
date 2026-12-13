using BuildingBlocks.Domain;
using BuildingBlocks.Results;

namespace TaxVision.Auth.Domain.Tenants;

/// <summary>
/// CP-09 (D-91): días que el cliente del portal de una oficina cerrada puede entrar solo a descargar sus documentos y
/// recibos. Una sola fila (<see cref="GlobalId"/>) que cambia PlatformAdmin en la consola; el historial va en la
/// auditoría de Auth. Se lee al recibir el cierre: cambiarla no mueve el plazo de oficinas ya cerradas.
/// </summary>
public sealed class ClosedOfficePortalPolicy
{
    public const string GlobalId = "global";
    public const int DefaultDownloadDays = 30;
    public const int MinDownloadDays = 7;
    public const int MaxDownloadDays = 90;

    private ClosedOfficePortalPolicy() { }

    public string Id { get; private set; } = GlobalId;

    public int DownloadDays { get; private set; }

    public DateTime UpdatedAtUtc { get; private set; }

    [UserReference(UserReferenceKind.Provenance)]
    public Guid UpdatedBy { get; private set; }

    /// <summary>Concurrencia optimista: si dos operadores guardan a la vez, el segundo recibe un conflicto.</summary>
    public byte[] Version { get; private set; } = [];

    public static ClosedOfficePortalPolicy CreateDefault(DateTime nowUtc) =>
        new()
        {
            DownloadDays = DefaultDownloadDays,
            UpdatedAtUtc = nowUtc,
            UpdatedBy = Guid.Empty,
        };

    public Result Change(int downloadDays, string reason, Guid actorUserId, DateTime nowUtc)
    {
        if (downloadDays is < MinDownloadDays or > MaxDownloadDays)
            return Result.Failure(
                new Error(
                    "ClosedOfficePortalPolicy.OutOfRange",
                    $"Download days must be between {MinDownloadDays} and {MaxDownloadDays}."
                )
            );

        if (string.IsNullOrWhiteSpace(reason))
            return Result.Failure(new Error("ClosedOfficePortalPolicy.ReasonRequired", "A reason is required."));

        DownloadDays = downloadDays;
        UpdatedAtUtc = nowUtc;
        UpdatedBy = actorUserId;
        return Result.Success();
    }

    /// <summary>Fin del plazo de descarga de una oficina cerrada en <paramref name="closedAtUtc"/>.</summary>
    public DateTime WindowEndsAt(DateTime closedAtUtc) => closedAtUtc.AddDays(DownloadDays);
}
