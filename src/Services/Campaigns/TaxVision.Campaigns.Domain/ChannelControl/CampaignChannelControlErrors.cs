using BuildingBlocks.Results;

namespace TaxVision.Campaigns.Domain.ChannelControl;

/// <summary>Errores del control de canal (<see cref="CampaignChannelControl"/>).</summary>
public static class CampaignChannelControlErrors
{
    public static readonly Error TenantRequired = new("CampaignChannelControl.Tenant", "TenantId is required.");
    public static readonly Error ChannelNotControlled = new(
        "CampaignChannelControl.ChannelNotControlled",
        "Only the Push and In-App channels can be restricted."
    );
    public static readonly Error ReasonRequired = new(
        "CampaignChannelControl.ReasonRequired",
        "A reason is required to change the channel state."
    );
    public static readonly Error ReasonTooLong = new(
        "CampaignChannelControl.ReasonTooLong",
        "The reason exceeds the maximum length."
    );
    public static readonly Error ThrottleEndInPast = new(
        "CampaignChannelControl.ThrottleEndInPast",
        "A temporary restriction needs an end in the future."
    );
    public static readonly Error InvalidTransition = new(
        "CampaignChannelControl.InvalidTransition",
        "The channel is already under a stricter restriction."
    );
    public static readonly Error NotBlocked = new(
        "CampaignChannelControl.NotBlocked",
        "The channel is not restricted."
    );
    public static readonly Error StateNotSettable = new(
        "CampaignChannelControl.StateNotSettable",
        "This state is derived from the quota and cannot be set by hand."
    );
}
