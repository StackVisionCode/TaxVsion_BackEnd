using BuildingBlocks.Results;

namespace TaxVision.Customer.Domain.Customers;

public enum Language
{
    Es,
    En,
    Pt,
    Fr,
}

/// <summary>DP-05: en altas y ediciones solo se elige En o Es (En si no viene). Pt y Fr quedan en el enum para
/// seguir leyendo las fichas que ya los tienen.</summary>
public static class CustomerLanguages
{
    public const Language Default = Language.En;

    public static bool IsSelectable(Language language) => language is Language.En or Language.Es;

    public static Error NotSupported(Language language) =>
        new Error(
            "Customer.LanguageNotSupported",
            $"The language {language} cannot be chosen; use En or Es."
        ).WithParams(("language", language.ToString()));
}
