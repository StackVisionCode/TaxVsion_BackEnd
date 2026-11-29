using BuildingBlocks.Results;

namespace TaxVision.Campaigns.Domain.Campaigns;

/// <summary>
/// Texto de un aviso Push de campaña: cabe en la pantalla bloqueada (título 65, cuerpo 240) y solo personaliza con el
/// nombre. El correo y el teléfono no se muestran en un aviso.
/// </summary>
public sealed record PushNotificationText
{
    public const int MaxTitleLength = 65;
    public const int MaxBodyLength = 240;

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

        var variable = CampaignNoticeVariables.FirstNotAllowed(title) ?? CampaignNoticeVariables.FirstNotAllowed(body);
        return variable is null
            ? Result.Success(new PushNotificationText(title, body))
            : Result.Failure<PushNotificationText>(CampaignErrors.VariableNotAllowed(variable));
    }
}
