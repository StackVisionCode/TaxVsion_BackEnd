using System.Text.RegularExpressions;
using BuildingBlocks.Results;

namespace TaxVision.Campaigns.Domain.Campaigns;

/// <summary>
/// Texto de un aviso Push de campaña: cabe en la pantalla bloqueada (título 65, cuerpo 240) y solo personaliza con el
/// nombre. El correo y el teléfono no se muestran en un aviso.
/// </summary>
public sealed partial record PushNotificationText
{
    public const int MaxTitleLength = 65;
    public const int MaxBodyLength = 240;

    private static readonly HashSet<string> AllowedVariables = new(StringComparer.OrdinalIgnoreCase)
    {
        "first_name",
        "full_name",
    };

    private PushNotificationText(string? title, string body)
    {
        Title = title;
        Body = body;
    }

    public string? Title { get; }
    public string Body { get; }

    public static Result<PushNotificationText> Create(string? title, string body)
    {
        if (title is { Length: > MaxTitleLength })
            return Result.Failure<PushNotificationText>(CampaignErrors.PushTitleTooLong);
        if (body.Length > MaxBodyLength)
            return Result.Failure<PushNotificationText>(CampaignErrors.PushBodyTooLong);

        var variable = FirstVariableNotAllowed(title) ?? FirstVariableNotAllowed(body);
        return variable is null
            ? Result.Success(new PushNotificationText(title, body))
            : Result.Failure<PushNotificationText>(CampaignErrors.VariableNotAllowed(variable));
    }

    private static string? FirstVariableNotAllowed(string? text)
    {
        if (string.IsNullOrEmpty(text))
            return null;

        foreach (Match match in VariableRegex().Matches(text))
        {
            var name = match.Groups[1].Value;
            if (!AllowedVariables.Contains(name))
                return name;
        }
        return null;
    }

    [GeneratedRegex(@"\{\{\s*([a-zA-Z0-9_]+)\s*\}\}")]
    private static partial Regex VariableRegex();
}
