namespace TaxVision.CloudStorage.Application.Administration;

/// <summary>
/// PC-08: en la auditoría que ve la oficina, las acciones legales y de moderación de TaxOffix salen sin la IP del
/// operador ni las notas (motivo, notas del revisor, datos del reclamante). La contranotificación es de la oficina.
/// </summary>
public static class StorageAuditRedaction
{
    private static readonly string[] PlatformPrefixes = ["dmca.", "moderation.", "file.legal_hold_"];
    private const string OfficeCounterNotice = "dmca.counter_notice.submitted";

    // PC-07, PC-20: no alertar a quien subió el material.
    private static readonly string[] HiddenFromOffice =
    [
        "moderation.reported",
        "moderation.ncmec_reported",
        "moderation.evidence_blocked",
        "moderation.evidence_unblocked",
    ];

    public static bool IsHiddenFromOffice(AuditEntryResponse entry) => HiddenFromOffice.Contains(entry.Action);

    public static AuditEntryResponse ForOffice(AuditEntryResponse entry) =>
        IsPlatformAction(entry.Action) ? entry with { IpAddress = null, Details = null } : entry;

    private static bool IsPlatformAction(string action) =>
        action != OfficeCounterNotice && PlatformPrefixes.Any(p => action.StartsWith(p, StringComparison.Ordinal));
}
