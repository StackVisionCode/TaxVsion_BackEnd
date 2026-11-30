using BuildingBlocks.Results;

namespace TaxVision.Campaigns.Domain.FreeChannels;

/// <summary>CMP-030: en campañas solo cuentan los dispositivos con actividad en esta ventana. La aplica Notification.</summary>
public sealed record DeviceFreshness
{
    public const int MinDays = 1;
    public const int MaxDays = 90;

    private DeviceFreshness(int days) => Days = days;

    public int Days { get; }

    public TimeSpan MaxIdle => TimeSpan.FromDays(Days);

    public static DeviceFreshness Default { get; } = new(30);

    public static Result<DeviceFreshness> FromDays(int days) =>
        days is < MinDays or > MaxDays
            ? Result.Failure<DeviceFreshness>(FreeChannelPolicyErrors.DeviceFreshnessOutOfRange)
            : Result.Success(new DeviceFreshness(days));

    public override string ToString() => $"{Days} days";
}
