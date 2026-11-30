using BuildingBlocks.Persistence;
using BuildingBlocks.Results;
using TaxVision.Campaigns.Application.Campaigns.Abstractions;
using TaxVision.Campaigns.Application.Campaigns.Channels;
using TaxVision.Campaigns.Domain.Campaigns;

namespace TaxVision.Campaigns.Application.Campaigns.Commands;

// ─────────────────────────── Update (Draft only) ───────────────────────────

/// <summary>Edita una campaña en Draft: nombre, canales y contenido. Fuera de Draft el aggregate rechaza.</summary>
public sealed record UpdateCampaignCommand(
    Guid TenantId,
    Guid CampaignId,
    string Name,
    CampaignChannel Channels,
    string Message,
    string? Subject,
    IReadOnlyList<ChannelContentInput>? Contents = null,
    // Sin valor conserva el propósito; una campaña antigua sin propósito tiene que elegirlo.
    CampaignPurpose? Purpose = null
);

public static class UpdateCampaignHandler
{
    public static async Task<Result<CampaignResponse>> Handle(
        UpdateCampaignCommand command,
        ICampaignRepository campaigns,
        IUnitOfWork unitOfWork,
        CampaignChannelAvailability channelAvailability,
        CancellationToken ct
    )
    {
        var campaign = await campaigns.GetByIdAsync(command.TenantId, command.CampaignId, ct);
        if (campaign is null)
            return Result.Failure<CampaignResponse>(CampaignErrors.NotFound);

        var available = await channelAvailability.EnsureAvailableAsync(command.Channels, ct);
        var edited = available.IsSuccess ? ApplyEdits(campaign, command) : available;
        if (edited.IsFailure)
            return Result.Failure<CampaignResponse>(edited.Error);

        await unitOfWork.SaveChangesAsync(ct);
        return Result.Success(CampaignResponse.From(campaign));
    }

    private static Result ApplyEdits(Campaign campaign, UpdateCampaignCommand command)
    {
        var purpose = campaign.ChoosePurpose(command.Purpose);
        if (purpose.IsFailure)
            return purpose;
        var rename = campaign.Rename(command.Name);
        if (rename.IsFailure)
            return rename;
        var channels = campaign.SetChannels(command.Channels);
        if (channels.IsFailure)
            return channels;
        var content = campaign.SetContent(command.Message, command.Subject);
        if (content.IsSuccess)
            content = CampaignContentApplier.Apply(campaign, command.Contents);
        // Los textos Push e In-App se revisan con la campaña ya armada (pueden caer al mensaje base).
        return content.IsFailure ? content : campaign.EnsureNoticesFit();
    }
}

// ─────────────────────────── Mark ready ───────────────────────────

public sealed record MarkCampaignReadyCommand(Guid TenantId, Guid CampaignId);

public static class MarkCampaignReadyHandler
{
    public static async Task<Result<CampaignResponse>> Handle(
        MarkCampaignReadyCommand command,
        ICampaignRepository campaigns,
        IUnitOfWork unitOfWork,
        CancellationToken ct
    )
    {
        var campaign = await campaigns.GetByIdAsync(command.TenantId, command.CampaignId, ct);
        if (campaign is null)
            return Result.Failure<CampaignResponse>(CampaignErrors.NotFound);

        var ready = campaign.MarkReady();
        if (ready.IsFailure)
            return Result.Failure<CampaignResponse>(ready.Error);

        await unitOfWork.SaveChangesAsync(ct);
        return Result.Success(CampaignResponse.From(campaign));
    }
}

// ─────────────────────────── Delete ───────────────────────────

public sealed record DeleteCampaignCommand(Guid TenantId, Guid CampaignId);

public static class DeleteCampaignHandler
{
    public static async Task<Result> Handle(
        DeleteCampaignCommand command,
        ICampaignRepository campaigns,
        IUnitOfWork unitOfWork,
        CancellationToken ct
    )
    {
        var campaign = await campaigns.GetByIdAsync(command.TenantId, command.CampaignId, ct);
        if (campaign is null)
            return Result.Failure(CampaignErrors.NotFound);

        campaigns.Remove(campaign); // selecciones de remitente caen por cascade; runs históricos quedan
        await unitOfWork.SaveChangesAsync(ct);
        return Result.Success();
    }
}

// ─────────────────────────── Revert to draft ───────────────────────────

public sealed record RevertCampaignToDraftCommand(Guid TenantId, Guid CampaignId);

public static class RevertCampaignToDraftHandler
{
    public static async Task<Result<CampaignResponse>> Handle(
        RevertCampaignToDraftCommand command,
        ICampaignRepository campaigns,
        IUnitOfWork unitOfWork,
        CancellationToken ct
    )
    {
        var campaign = await campaigns.GetByIdAsync(command.TenantId, command.CampaignId, ct);
        if (campaign is null)
            return Result.Failure<CampaignResponse>(CampaignErrors.NotFound);

        var reverted = campaign.RevertToDraft();
        if (reverted.IsFailure)
            return Result.Failure<CampaignResponse>(reverted.Error);

        await unitOfWork.SaveChangesAsync(ct);
        return Result.Success(CampaignResponse.From(campaign));
    }
}

// ─────────────────────────── Archive ───────────────────────────

public sealed record ArchiveCampaignCommand(Guid TenantId, Guid CampaignId);

public static class ArchiveCampaignHandler
{
    public static async Task<Result<CampaignResponse>> Handle(
        ArchiveCampaignCommand command,
        ICampaignRepository campaigns,
        IUnitOfWork unitOfWork,
        CancellationToken ct
    )
    {
        var campaign = await campaigns.GetByIdAsync(command.TenantId, command.CampaignId, ct);
        if (campaign is null)
            return Result.Failure<CampaignResponse>(CampaignErrors.NotFound);

        var archived = campaign.Archive();
        if (archived.IsFailure)
            return Result.Failure<CampaignResponse>(archived.Error);

        await unitOfWork.SaveChangesAsync(ct);
        return Result.Success(CampaignResponse.From(campaign));
    }
}
