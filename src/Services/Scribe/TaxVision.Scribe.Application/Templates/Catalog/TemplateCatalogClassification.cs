using TaxVision.Scribe.Domain.Templates;

namespace TaxVision.Scribe.Application.Templates.Catalog;

/// <summary>Categoría y destinatario de cada clave para los filtros del catálogo (04 §5.2 y §5.4), por familia.</summary>
public static class TemplateCatalogClassification
{
    public static string CategoryOf(string templateKey) =>
        templateKey switch
        {
            _ when templateKey.StartsWith("sig.preparer_", StringComparison.Ordinal)
                    || templateKey.StartsWith("sig.auto_send", StringComparison.Ordinal) => "team",
            _ when templateKey.StartsWith("auth.user_offboarding", StringComparison.Ordinal) => "team",
            _ when templateKey.StartsWith("auth.", StringComparison.Ordinal)
                    || templateKey.EndsWith("otp_code", StringComparison.Ordinal)
                    || templateKey.StartsWith("demo.verification", StringComparison.Ordinal)
                    || templateKey == "task.form_access_code.v1" => "account",
            _ when templateKey.StartsWith("sig.", StringComparison.Ordinal) => "signatures",
            _ when templateKey.StartsWith("calendar.", StringComparison.Ordinal)
                    || templateKey.StartsWith("communication.meeting.", StringComparison.Ordinal)
                    || templateKey.StartsWith("demo.", StringComparison.Ordinal) => "appointments",
            _ when templateKey.StartsWith("task.", StringComparison.Ordinal)
                    || templateKey.StartsWith("storage.share", StringComparison.Ordinal) => "clients",
            _ when templateKey.StartsWith("billing.", StringComparison.Ordinal) => "billing",
            _ when templateKey.StartsWith("subscription.", StringComparison.Ordinal)
                    || templateKey.StartsWith("onboarding.", StringComparison.Ordinal)
                    || templateKey.StartsWith("wallet.", StringComparison.Ordinal)
                    || templateKey.StartsWith("giftcards.", StringComparison.Ordinal)
                    || templateKey.StartsWith("referral.", StringComparison.Ordinal) => "subscription",
            _ => "team",
        };

    public static string AudienceOf(string templateKey, SenderPolicy policy) =>
        templateKey switch
        {
            _ when policy is SenderPolicy.SystemBranded or SenderPolicy.OfficePreferred => "clients",
            _ when templateKey is "auth.invitation" or "auth.welcome" or "onboarding.otp_code" => "newUsers",
            _ when templateKey.StartsWith("subscription.", StringComparison.Ordinal)
                    || templateKey.StartsWith("onboarding.", StringComparison.Ordinal)
                    || templateKey.StartsWith("wallet.", StringComparison.Ordinal)
                    || templateKey.StartsWith("payments.", StringComparison.Ordinal) => "owner",
            _ => "team",
        };
}
