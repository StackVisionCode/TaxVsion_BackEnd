using BuildingBlocks.Messaging;
using BuildingBlocks.Messaging.TenantIntegrationEvents;
using TaxVision.Tenant.Application.Profiles.Abstractions;
using TaxVision.Tenant.Application.Purge;
using TaxVision.Tenant.Application.Tenants.Abstractions;
using TaxVision.Tenant.Domain;
using TaxVision.Tenant.Domain.Purge;

namespace TaxVision.Tenant.Application.Tenants.Retention;

/// <summary>
/// V2-F5-L09: un paso del job de retención para una oficina. El agregado decide qué toca hoy y lo anota; aquí solo se
/// arma el aviso o, al vencer, la solicitud de purga junto con su corrida (V2-F5-L10). La unidad del job confirma la
/// fila y el mensaje juntos. Nada se borra aquí.
/// </summary>
public static class TenantRetention
{
    /// <summary>Lo que hay que publicar (null si hoy no tocaba nada).</summary>
    public static async Task<IntegrationEvent?> AdvanceAsync(
        Guid tenantId,
        DateTime nowUtc,
        string correlationId,
        ITenantRepository tenants,
        ITenantPurgeRunRepository runs,
        IOfficeProfileRepository profiles,
        CancellationToken ct
    )
    {
        var tenant = await tenants.GetByIdAsync(tenantId, ct);
        if (tenant is null)
            return null;

        var step = tenant.AdvanceRetention(nowUtc);
        return step switch
        {
            TenantRetentionStep.UpcomingNotice => await NoticeAsync(
                tenant,
                TenantPurgeNoticeStages.Upcoming,
                correlationId,
                profiles,
                ct
            ),
            TenantRetentionStep.PurgeDayNotice => await NoticeAsync(
                tenant,
                TenantPurgeNoticeStages.PurgeDay,
                correlationId,
                profiles,
                ct
            ),
            TenantRetentionStep.PurgeRequest => await StartPurgeAsync(tenant, nowUtc, correlationId, runs, ct),
            _ => null,
        };
    }

    /// <summary>Filtro de la consulta: purgas dentro del horizonte del primer aviso.</summary>
    public static DateTime NoticeHorizon(DateTime nowUtc) => nowUtc.AddDays(Domain.Tenant.PurgeNoticeDays);

    // CP-11: el correo de contacto del perfil va de respaldo por si no queda dueño ni administrador activo.
    private static async Task<TenantPurgeNoticeDueIntegrationEvent> NoticeAsync(
        Domain.Tenant tenant,
        string stage,
        string correlationId,
        IOfficeProfileRepository profiles,
        CancellationToken ct
    ) =>
        new()
        {
            TenantId = tenant.Id,
            CorrelationId = correlationId,
            OfficeTenantId = tenant.Id,
            Stage = stage,
            ClosedAtUtc = tenant.ClosedAtUtc!.Value,
            ExportWindowEndsAtUtc = tenant.ExportWindowEndsAtUtc!.Value,
            PurgeScheduledAtUtc = tenant.PurgeScheduledAtUtc!.Value,
            FallbackEmail = (await profiles.GetAsync(tenant.Id, ct))?.Email,
        };

    private static async Task<IntegrationEvent?> StartPurgeAsync(
        Domain.Tenant tenant,
        DateTime nowUtc,
        string correlationId,
        ITenantPurgeRunRepository runs,
        CancellationToken ct
    )
    {
        // Una corrida por oficina (índice único): si ya existe, no se repite la solicitud.
        if (await runs.GetByTenantAsync(tenant.Id, ct) is not null)
            return null;

        var run = TenantPurgeRun.Start(tenant.Id, tenant.ClosedAtUtc!.Value, TenantPurgeParticipants.Services, nowUtc);
        if (run.IsFailure)
            return null;

        await runs.AddAsync(run.Value, ct);
        return TenantPurgeRequests.For(run.Value, correlationId);
    }
}
