using BuildingBlocks.Results;
using Microsoft.Extensions.Options;
using TaxVision.Campaigns.Application.Campaigns.Abstractions;
using TaxVision.Campaigns.Application.FreeChannels;
using TaxVision.Campaigns.Application.Runs;
using TaxVision.Campaigns.Application.Runs.Abstractions;
using TaxVision.Campaigns.Application.Runs.Audience;
using TaxVision.Campaigns.Application.Runs.Commands;
using TaxVision.Campaigns.Application.Scheduling.Abstractions;
using TaxVision.Campaigns.Application.Settings.SmsWindow;
using TaxVision.Campaigns.Domain.Campaigns;
using TaxVision.Campaigns.Domain.Runs;
using TaxVision.Campaigns.Domain.Scheduling;
using Wolverine;

namespace TaxVision.Campaigns.Application.Scheduling.Commands;

/// <summary>El run del slot: el que ya existe (un intento anterior no terminó) o uno nuevo con la audiencia de ahora.</summary>
public sealed class ScheduledRunOpener(
    ICampaignRepository campaigns,
    ICampaignRunRepository runs,
    CampaignAudienceService audience,
    IOfficeTimeZone zones,
    IOptions<CampaignSchedulerOptions> schedulerOptions,
    ICampaignSmsWindowRepository smsWindows,
    FreeChannelGuard freeChannels
)
{
    // Actor de sistema cuando el agendado no tiene creador.
    private static readonly Guid SchedulerActor = new("5c4ed011-0000-0000-0000-0000005c4ed0");

    public async Task<Result<OpenedCampaignRun>> OpenAsync(
        CampaignSchedule schedule,
        ScheduledSlot slot,
        IMessageBus bus,
        CancellationToken ct
    )
    {
        var campaign = await campaigns.GetByIdAsync(schedule.TenantId, schedule.CampaignId, ct);
        if (campaign is null)
            return Result.Failure<OpenedCampaignRun>(CampaignErrors.NotFound);
        // Volvió a borrador o se archivó: el slot se salta como cualquier regla de negocio.
        var ready = campaign.EnsureReadyToSend();
        if (ready.IsFailure)
            return Result.Failure<OpenedCampaignRun>(ready.Error);

        // P12: un SMS fuera de la ventana de la oficina espera a la próxima apertura (los contactos no traen zona).
        if (campaign.Channels.HasFlag(CampaignChannel.Sms))
        {
            // P32: la ventana de la oficina si la acortó; si no, la de la plataforma.
            var office = await smsWindows.GetAsync(schedule.TenantId, ct);
            var platform = schedulerOptions.Value;
            var opening = SmsSendWindow.NextOpening(
                slot.SlotUtc,
                await zones.ResolveAsync(schedule.TenantId, ct),
                office?.Opens ?? TimeOnly.FromTimeSpan(platform.SmsWindowOpens),
                office?.Closes ?? TimeOnly.FromTimeSpan(platform.SmsWindowCloses)
            );
            if (opening is { } until)
            {
                await bus.InvokeAsync<Result>(
                    new DeferScheduledSlotCommand(schedule.TenantId, schedule.Id, slot.LeaseToken, slot.SlotUtc, until),
                    ct
                );
                return Result.Failure<OpenedCampaignRun>(CampaignScheduleErrors.OutsideSmsWindow);
            }
        }

        // CMP-017: un Push en las horas silenciosas de la oficina espera a las 08:00, igual que el SMS.
        if (
            await freeChannels.QuietHoursDeferralAsync(schedule.TenantId, campaign.Channels, slot.SlotUtc, ct) is
            { } morning
        )
        {
            await bus.InvokeAsync<Result>(
                new DeferScheduledSlotCommand(schedule.TenantId, schedule.Id, slot.LeaseToken, slot.SlotUtc, morning),
                ct
            );
            return Result.Failure<OpenedCampaignRun>(CampaignScheduleErrors.InsidePushQuietHours);
        }

        var existing = await runs.GetByIdAsync(schedule.TenantId, ScheduledRunId.For(schedule.Id, slot.SlotUtc), ct);
        if (existing is not null)
            return existing.Status == CampaignRunStatus.Created
                ? Result.Success(OpenedCampaignRun.From(existing))
                : Result.Failure<OpenedCampaignRun>(CampaignRunErrors.NotCreated);

        // A1 — dispara en nombre de quien agendó (o del sucesor) y con SU visibilidad de clientes.
        var actor = schedule.EffectiveRunAsUserId ?? SchedulerActor;
        var resolved = await audience.ResolveAsync(
            campaign,
            new CampaignAudienceRequest(
                actor,
                schedule.ContactListIds(),
                [],
                schedule.IncludeCustomers,
                schedule.CustomerIds(),
                schedule.CreatorCanViewAllCustomers
            ),
            ct
        );
        if (resolved.IsFailure)
            return Result.Failure<OpenedCampaignRun>(resolved.Error);

        return await bus.InvokeAsync<Result<OpenedCampaignRun>>(
            new OpenCampaignRunCommand(schedule.TenantId, campaign.Id, actor, "Scheduled", resolved.Value, slot),
            ct
        );
    }
}
