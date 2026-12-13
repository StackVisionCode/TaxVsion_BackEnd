using BuildingBlocks.Results;

namespace TaxVision.Customer.Domain.Privacy;

/// <summary>
/// PB-07: reglas de privacidad de la plataforma, en una sola fila editable desde la consola. El plazo de respuesta
/// (45 días por defecto), los años de conservación de una declaración por IRC §6107 (3 por defecto) y, PB-14, los
/// años sin actividad tras los que un cliente archivado entra en la lista de revisión (7 por defecto).
/// </summary>
public sealed class PrivacySettings
{
    public const int SingletonId = 1;
    public const int DefaultRequestDeadlineDays = 45;
    public const int DefaultReturnRetentionYears = 3;
    public const int MinDeadlineDays = 1;
    public const int MaxDeadlineDays = 365;
    public const int MinReturnRetentionYears = 3;
    public const int MaxReturnRetentionYears = 10;
    public const int DefaultArchivedClientReviewYears = 7;
    public const int MinArchivedClientReviewYears = 1;
    public const int MaxArchivedClientReviewYears = 30;

    private PrivacySettings() { }

    public int Id { get; private set; } = SingletonId;
    public int RequestDeadlineDays { get; private set; } = DefaultRequestDeadlineDays;
    public int ReturnRetentionYears { get; private set; } = DefaultReturnRetentionYears;
    public int ArchivedClientReviewYears { get; private set; } = DefaultArchivedClientReviewYears;
    public DateTime? UpdatedAtUtc { get; private set; }

    /// <summary>Valores por defecto (los de la siembra) cuando la fila no existe.</summary>
    public static PrivacySettings Defaults() => new();

    public Result Update(
        int requestDeadlineDays,
        int returnRetentionYears,
        int archivedClientReviewYears,
        DateTime nowUtc
    )
    {
        if (archivedClientReviewYears is < MinArchivedClientReviewYears or > MaxArchivedClientReviewYears)
            return Result.Failure(
                new Error(
                    "PrivacySettings.ArchivedClientReviewYears",
                    $"The archived client review must be between {MinArchivedClientReviewYears} and {MaxArchivedClientReviewYears} years."
                )
            );

        var updated = Update(requestDeadlineDays, returnRetentionYears, nowUtc);
        if (updated.IsSuccess)
            ArchivedClientReviewYears = archivedClientReviewYears;
        return updated;
    }

    public Result Update(int requestDeadlineDays, int returnRetentionYears, DateTime nowUtc)
    {
        if (requestDeadlineDays is < MinDeadlineDays or > MaxDeadlineDays)
            return Result.Failure(PrivacyRequestErrors.InvalidDeadline);
        // §6107 pide al menos 3 años: nunca menos.
        if (returnRetentionYears is < MinReturnRetentionYears or > MaxReturnRetentionYears)
            return Result.Failure(
                new Error(
                    "PrivacySettings.ReturnRetentionYears",
                    $"Return retention must be between {MinReturnRetentionYears} and {MaxReturnRetentionYears} years."
                )
            );

        RequestDeadlineDays = requestDeadlineDays;
        ReturnRetentionYears = returnRetentionYears;
        UpdatedAtUtc = nowUtc;
        return Result.Success();
    }
}
