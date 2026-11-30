using BuildingBlocks.Results;

namespace TaxVision.Campaigns.Domain.Scheduling;

/// <summary>Errores de dominio centralizados del aggregate <see cref="CampaignSchedule"/>.</summary>
public static class CampaignScheduleErrors
{
    public static readonly Error TenantRequired = new("CampaignSchedule.Tenant", "TenantId is required.");
    public static readonly Error CampaignRequired = new("CampaignSchedule.Campaign", "CampaignId is required.");
    public static readonly Error RunAtRequired = new("CampaignSchedule.RunAt", "A run time (UTC) is required.");
    public static readonly Error IntervalInvalid = new(
        "CampaignSchedule.Interval",
        "A recurring schedule needs a positive interval in minutes."
    );
    public static readonly Error EndBeforeStart = new(
        "CampaignSchedule.EndBeforeStart",
        "The end date must be after the first run."
    );
    public static readonly Error MaxOccurrencesInvalid = new(
        "CampaignSchedule.MaxOccurrences",
        "Max occurrences must be a positive number."
    );
    public static readonly Error NotActive = new("CampaignSchedule.NotActive", "The schedule is not active.");
    public static readonly Error NotPaused = new("CampaignSchedule.NotPaused", "The schedule is not paused.");
    public static readonly Error InvalidTransition = new(
        "CampaignSchedule.InvalidTransition",
        "Invalid state transition."
    );
    public static readonly Error NotFound = new("CampaignSchedule.NotFound", "Schedule not found.");

    // Otro claim tomó el slot o el agendado cambió desde el claim: este disparo no hace nada.
    public static readonly Error LeaseLost = new("CampaignSchedule.LeaseLost", "The schedule lease is no longer held.");

    // Oficina sin el módulo: el único no se consume; espera a la reactivación.
    public static readonly Error ModuleDisabled = new(
        "CampaignSchedule.ModuleDisabled",
        "The office does not have the Campaigns module; the schedule waits."
    );
    public static readonly Error OutsideSmsWindow = new(
        "CampaignSchedule.OutsideSmsWindow",
        "Text messages are only sent within the allowed hours; the run waits for the next opening."
    );

    // CMP-016: con Push o In-App el agendado no repite antes del mínimo de la política (24 h al aprobarse).
    public static readonly Error IntervalTooShort = new(
        "Campaign.Schedule.IntervalTooShort",
        "Schedules with push or in-app messages can't repeat this often."
    );

    public static Error IntervalTooShortFor(FreeChannels.MinimumRecurrence minimum) =>
        IntervalTooShort.WithParams(("minimumHours", (int)minimum.Interval.TotalHours));

    // CMP-017: el slot con Push cae en las horas silenciosas; espera a las 08:00 sin saltarse.
    public static readonly Error InsidePushQuietHours = new(
        "CampaignSchedule.InsidePushQuietHours",
        "Push messages are not sent at night; the run waits until 8:00 AM."
    );
    public static readonly Error SuccessorRequired = new(
        "CampaignSchedule.SuccessorRequired",
        "A successor is required to hand over the schedule."
    );
    public static readonly Error ResumeTakeoverNotAllowed = new(
        "CampaignSchedule.ResumeTakeoverNotAllowed",
        "The person this schedule sends on behalf of can no longer send campaigns, and you can't take it over: you need permission to send campaigns in this office."
    );
}
