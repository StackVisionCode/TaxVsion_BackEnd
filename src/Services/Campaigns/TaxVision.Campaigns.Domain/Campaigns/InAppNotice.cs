using BuildingBlocks.Results;

namespace TaxVision.Campaigns.Domain.Campaigns;

/// <summary>
/// Aviso In-App de una campaña: entra en la bandeja del portal (título 200, cuerpo 1 000, texto plano), solo
/// personaliza con el nombre, caduca a los 1–90 días (30 por defecto) y puede llevar un botón a un destino de la
/// lista cerrada.
/// </summary>
public sealed record InAppNotice
{
    public const int MaxTitleLength = 200;
    public const int MaxBodyLength = 1000;
    public const int DefaultExpiresAfterDays = 30;
    public const int MinExpiresAfterDays = 1;
    public const int MaxExpiresAfterDays = 90;

    private InAppNotice(string? title, string body, int expiresAfterDays, CampaignInAppAction? action)
    {
        Title = title;
        Body = body;
        ExpiresAfterDays = expiresAfterDays;
        Action = action;
    }

    public string? Title { get; }
    public string Body { get; }
    public int ExpiresAfterDays { get; }
    public CampaignInAppAction? Action { get; }

    /// <summary>Hora en que el aviso deja de verse, contada desde el envío.</summary>
    public DateTime ExpiresAt(DateTime sentAtUtc) => sentAtUtc.AddDays(ExpiresAfterDays);

    public static Result<InAppNotice> Create(
        string? title,
        string body,
        int? expiresAfterDays = null,
        string? action = null
    )
    {
        if (title is { Length: > MaxTitleLength })
            return Result.Failure<InAppNotice>(CampaignErrors.InAppTitleTooLong);
        if (body.Length > MaxBodyLength)
            return Result.Failure<InAppNotice>(CampaignErrors.InAppBodyTooLong);

        var variable = CampaignNoticeVariables.FirstNotAllowed(title) ?? CampaignNoticeVariables.FirstNotAllowed(body);
        if (variable is not null)
            return Result.Failure<InAppNotice>(CampaignErrors.VariableNotAllowed(variable));

        var days = expiresAfterDays ?? DefaultExpiresAfterDays;
        if (days is < MinExpiresAfterDays or > MaxExpiresAfterDays)
            return Result.Failure<InAppNotice>(CampaignErrors.InAppExpiryOutOfRange);

        var button = ParseAction(action);
        return button.IsFailure
            ? Result.Failure<InAppNotice>(button.Error)
            : Result.Success(new InAppNotice(title, body, days, button.Value));
    }

    // Solo nombres de la lista: un número, una combinación o una URL no son un destino.
    private static Result<CampaignInAppAction?> ParseAction(string? action)
    {
        if (string.IsNullOrWhiteSpace(action))
            return Result.Success<CampaignInAppAction?>(null);
        var trimmed = action.Trim();
        foreach (var name in Enum.GetNames<CampaignInAppAction>())
            if (string.Equals(name, trimmed, StringComparison.OrdinalIgnoreCase))
                return Result.Success<CampaignInAppAction?>(Enum.Parse<CampaignInAppAction>(name));
        return Result.Failure<CampaignInAppAction?>(CampaignErrors.InAppActionNotAllowed(trimmed));
    }
}
