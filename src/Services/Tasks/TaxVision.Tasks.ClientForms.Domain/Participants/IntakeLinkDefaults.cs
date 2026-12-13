using BuildingBlocks.Domain;
using BuildingBlocks.Results;

namespace TaxVision.Tasks.ClientForms.Domain.Participants;

/// <summary>
/// D-54 (SP-34): vencimiento y tope que recibe un enlace público de captación cuando la oficina no los elige.
/// Es de plataforma (una sola fila) y lo cambia un operador desde la consola, sin redespliegue.
/// </summary>
public sealed class IntakeLinkDefaults
{
    public static readonly Guid SingletonId = new("5e7a1c3b-0d54-4a90-9c11-1d0000000054");
    public const int InitialLifetimeDays = 90;
    public const int InitialMaxSubmissions = 500;
    public const int MaxLifetimeDays = 365;
    public const int MaxSubmissionsLimit = 100_000;

    public static readonly Error Invalid = new(
        "FormIntakeLink.DefaultsInvalid",
        $"Lifetime must be 1 to {MaxLifetimeDays} days and the cap 1 to {MaxSubmissionsLimit} submissions."
    );

    private IntakeLinkDefaults() { }

    public Guid Id { get; private set; }
    public int LifetimeDays { get; private set; }
    public int MaxSubmissions { get; private set; }

    [UserReference(UserReferenceKind.Provenance, Note = "Operador de plataforma que cambió los valores.")]
    public Guid? UpdatedByUserId { get; private set; }
    public DateTime? UpdatedAtUtc { get; private set; }

    public static IntakeLinkDefaults Initial() =>
        new()
        {
            Id = SingletonId,
            LifetimeDays = InitialLifetimeDays,
            MaxSubmissions = InitialMaxSubmissions,
        };

    // Lo que eligió la oficina se respeta; lo vacío toma el valor de plataforma.
    public (DateTime ExpiresAtUtc, int MaxSubmissions) Apply(
        DateTime? expiresAtUtc,
        int? maxSubmissions,
        DateTime nowUtc
    ) => (expiresAtUtc ?? nowUtc.AddDays(LifetimeDays), maxSubmissions ?? MaxSubmissions);

    public Result Change(int lifetimeDays, int maxSubmissions, Guid byUserId, DateTime nowUtc)
    {
        if (
            lifetimeDays is < 1 or > MaxLifetimeDays
            || maxSubmissions is < 1 or > MaxSubmissionsLimit
            || byUserId == Guid.Empty
        )
            return Result.Failure(Invalid);

        LifetimeDays = lifetimeDays;
        MaxSubmissions = maxSubmissions;
        UpdatedByUserId = byUserId;
        UpdatedAtUtc = nowUtc;
        return Result.Success();
    }
}
