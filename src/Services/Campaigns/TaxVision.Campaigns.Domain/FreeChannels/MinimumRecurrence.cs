using BuildingBlocks.Results;
using TaxVision.Campaigns.Domain.Campaigns;
using TaxVision.Campaigns.Domain.Scheduling;

namespace TaxVision.Campaigns.Domain.FreeChannels;

/// <summary>CMP-016: un agendado con Push o In-App no repite más seguido que este intervalo.</summary>
public sealed record MinimumRecurrence
{
    public const int MinHours = 1;
    public const int MaxHours = 168;

    private MinimumRecurrence(TimeSpan interval) => Interval = interval;

    public TimeSpan Interval { get; }

    public static MinimumRecurrence Default { get; } = new(TimeSpan.FromHours(24));

    public static Result<MinimumRecurrence> FromHours(int hours) =>
        hours is < MinHours or > MaxHours
            ? Result.Failure<MinimumRecurrence>(FreeChannelPolicyErrors.MinimumRecurrenceOutOfRange)
            : Result.Success(new MinimumRecurrence(TimeSpan.FromHours(hours)));

    /// <summary>El agendado lleva Push o In-App y repite más seguido que el mínimo.</summary>
    public bool IsViolatedBy(RecurrenceFrequency frequency, int? intervalMinutes, CampaignChannel channels) =>
        FreeCampaignChannels.AnyIn(channels) && Repeats(frequency, intervalMinutes) < Interval;

    private static TimeSpan Repeats(RecurrenceFrequency frequency, int? intervalMinutes) =>
        frequency switch
        {
            RecurrenceFrequency.Hourly => TimeSpan.FromHours(1),
            RecurrenceFrequency.Daily => TimeSpan.FromDays(1),
            RecurrenceFrequency.Weekly => TimeSpan.FromDays(7),
            RecurrenceFrequency.Monthly => TimeSpan.FromDays(28),
            _ => TimeSpan.FromMinutes(intervalMinutes ?? 0),
        };

    public override string ToString() => $"{Interval.TotalHours:0} h";
}
