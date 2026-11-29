using BuildingBlocks.Results;

namespace TaxVision.Campaigns.Domain.ChannelControl;

/// <summary>Motivo de un cambio de estado: código obligatorio y nota libre solo para la plataforma.</summary>
public sealed record ChannelControlReason
{
    public const int MaxCodeLength = 64;
    public const int MaxNoteLength = 500;

    private ChannelControlReason(string code, string? note)
    {
        Code = code;
        Note = note;
    }

    public string Code { get; }
    public string? Note { get; }

    /// <summary>Señal automática: más del 20 % de tokens inválidos en un run.</summary>
    public static ChannelControlReason InvalidTokens { get; } = new("invalid_tokens", null);

    /// <summary>Segunda señal de tokens inválidos en 7 días.</summary>
    public static ChannelControlReason InvalidTokensRepeated { get; } = new("invalid_tokens_repeated", null);

    public static Result<ChannelControlReason> Create(string? code, string? note)
    {
        if (string.IsNullOrWhiteSpace(code))
            return Result.Failure<ChannelControlReason>(CampaignChannelControlErrors.ReasonRequired);
        var trimmedNote = string.IsNullOrWhiteSpace(note) ? null : note.Trim();
        if (code.Trim().Length > MaxCodeLength || trimmedNote?.Length > MaxNoteLength)
            return Result.Failure<ChannelControlReason>(CampaignChannelControlErrors.ReasonTooLong);
        return Result.Success(new ChannelControlReason(code.Trim(), trimmedNote));
    }
}
