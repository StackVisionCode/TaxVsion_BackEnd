namespace TaxVision.Subscription.Domain.AddOns;

/// <summary>
/// Una cuota no enciende nada: sin el módulo o la función que la usa, su add-on no se ofrece (anexo de add-ons §4).
/// Por clave concedida, las claves que la edición debe tener en True.
/// </summary>
public static class AddOnPrerequisites
{
    private static readonly Dictionary<string, string[]> RequiredByKey = new(StringComparer.Ordinal)
    {
        ["communication.recording_minutes_per_period"] = ["module.meetings", "communication.recording_enabled"],
        ["communication.transcript_minutes_per_period"] = ["module.meetings", "communication.transcript_enabled"],
        ["email.max_connected_mailboxes"] = ["module.email"],
        ["financial.documents_per_month"] = ["module.financial_insights"],
    };

    public static IReadOnlyList<string> RequiredFor(string key) =>
        RequiredByKey.TryGetValue(key, out var required) ? required : [];
}
