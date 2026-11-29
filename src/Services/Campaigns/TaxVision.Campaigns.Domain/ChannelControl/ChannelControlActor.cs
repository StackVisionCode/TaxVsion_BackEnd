namespace TaxVision.Campaigns.Domain.ChannelControl;

/// <summary>Quién cambió el estado: el sistema (señal automática) o un PlatformAdmin por su id.</summary>
public sealed record ChannelControlActor
{
    private ChannelControlActor(string value) => Value = value;

    public string Value { get; }

    public static ChannelControlActor System { get; } = new("System");

    public static ChannelControlActor PlatformAdmin(Guid userId) => new(userId.ToString("D"));
}
