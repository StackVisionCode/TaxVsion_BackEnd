using BuildingBlocks.Domain;
using BuildingBlocks.Results;

namespace TaxVision.Auth.Domain.OfficeExports;

/// <summary>Plazos del pedido de exportación, editables en la consola. Una sola fila (<see cref="GlobalId"/>).</summary>
public sealed class OfficeExportPolicy
{
    public const string GlobalId = "global";

    public const int DefaultReleaseDays = 7;
    public const int MinReleaseDays = 1;
    public const int MaxReleaseDays = 30;
    public const int DefaultReminderDays = 2;
    public const int MinReminderDays = 1;
    public const int MaxReminderDays = 14;

    private OfficeExportPolicy() { }

    public string Id { get; private set; } = GlobalId;

    /// <summary>Días que quedan abiertas las descargas después de liberar.</summary>
    public int ReleaseDays { get; private set; }

    /// <summary>Cada cuántos días sin respuesta se vuelve a avisar a los operadores.</summary>
    public int ReminderDays { get; private set; }

    public DateTime UpdatedAtUtc { get; private set; }

    [UserReference(UserReferenceKind.Provenance)]
    public Guid UpdatedBy { get; private set; }

    public byte[] Version { get; private set; } = [];

    public static OfficeExportPolicy CreateDefault(DateTime nowUtc) =>
        new()
        {
            ReleaseDays = DefaultReleaseDays,
            ReminderDays = DefaultReminderDays,
            UpdatedAtUtc = nowUtc,
            UpdatedBy = Guid.Empty,
        };

    public Result Change(int releaseDays, int reminderDays, string? reason, Guid actorUserId, DateTime nowUtc)
    {
        if (
            releaseDays is < MinReleaseDays or > MaxReleaseDays
            || reminderDays is < MinReminderDays or > MaxReminderDays
        )
            return Result.Failure(
                new Error(
                    "OfficeExportPolicy.OutOfRange",
                    $"Downloads stay open {MinReleaseDays}-{MaxReleaseDays} days and reminders go out every "
                        + $"{MinReminderDays}-{MaxReminderDays} days."
                )
            );
        if (string.IsNullOrWhiteSpace(reason))
            return Result.Failure(new Error("OfficeExportPolicy.ReasonRequired", "A reason is required."));

        ReleaseDays = releaseDays;
        ReminderDays = reminderDays;
        UpdatedAtUtc = nowUtc;
        UpdatedBy = actorUserId;
        return Result.Success();
    }
}
