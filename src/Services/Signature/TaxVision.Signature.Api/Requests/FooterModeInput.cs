using BuildingBlocks.Results;
using TaxVision.Signature.Domain.Requests;

namespace TaxVision.Signature.Api.Requests;

/// <summary>Lee el modo de pie que manda el CRM: «Compact» o «None» (sin distinguir mayúsculas); vacío = sin valor.</summary>
public static class FooterModeInput
{
    public static Result<FooterMode?> Parse(string? raw, string errorCode)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return Result.Success<FooterMode?>(null);

        foreach (var mode in Enum.GetValues<FooterMode>())
            if (string.Equals(raw.Trim(), mode.ToString(), StringComparison.OrdinalIgnoreCase))
                return Result.Success<FooterMode?>(mode);

        return Result.Failure<FooterMode?>(new Error(errorCode, "FooterMode must be 'Compact' or 'None'."));
    }

    /// <summary>Un modo por documento, en el mismo orden; el primero inválido corta.</summary>
    public static Result<IReadOnlyList<FooterMode?>> ParseEach(IEnumerable<string?> raws)
    {
        var modes = new List<FooterMode?>();
        foreach (var raw in raws)
        {
            var mode = Parse(raw, DocumentInvalid);
            if (mode.IsFailure)
                return Result.Failure<IReadOnlyList<FooterMode?>>(mode.Error);
            modes.Add(mode.Value);
        }
        return Result.Success<IReadOnlyList<FooterMode?>>(modes);
    }

    public const string SettingsInvalid = "Signature.Settings.FooterModeInvalid";
    public const string DocumentInvalid = "Signature.Document.FooterModeInvalid";
}
