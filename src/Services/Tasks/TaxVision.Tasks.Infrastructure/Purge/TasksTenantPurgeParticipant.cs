using BuildingBlocks.CustomerVisibility;
using BuildingBlocks.Messaging.TenantIntegrationEvents;
using BuildingBlocks.Tenancy;
using BuildingBlocks.TenantTimeZones;
using Microsoft.EntityFrameworkCore;
using TaxVision.Tasks.ClientForms.Domain.Audit;
using TaxVision.Tasks.ClientForms.Domain.Consents;
using TaxVision.Tasks.ClientForms.Domain.Participants;
using TaxVision.Tasks.ClientForms.Domain.Requests;
using TaxVision.Tasks.ClientForms.Domain.Retention;
using TaxVision.Tasks.ClientForms.Domain.Settings;
using TaxVision.Tasks.ClientForms.Domain.Templates;
using TaxVision.Tasks.ClientForms.Domain.Versions;
using TaxVision.Tasks.Domain.Activity;
using TaxVision.Tasks.Domain.Backfill;
using TaxVision.Tasks.Domain.ClientRequests;
using TaxVision.Tasks.Domain.Dependencies;
using TaxVision.Tasks.Domain.Permissions;
using TaxVision.Tasks.Domain.Projections;
using TaxVision.Tasks.Domain.RateLimiting;
using TaxVision.Tasks.Domain.Series;
using TaxVision.Tasks.Domain.Statuses;
using TaxVision.Tasks.Domain.Tasks;
using TaxVision.Tasks.Domain.Templates;
using TaxVision.Tasks.Infrastructure.Persistence;

namespace TaxVision.Tasks.Infrastructure.Purge;

/// <summary>
/// V2-F5-L11: borra en la base de Tasks todo lo de una oficina purgada, hijas primero. Corre dentro de la transacción
/// del consumidor. Los adjuntos y PDF solo se borran como referencias: los binarios los purga CloudStorage. Los
/// consentimientos de formularios se conservan y, como su FK (Restrict) apunta a la solicitud y al aviso, esas filas
/// padre (y la versión y plantilla de la solicitud) quedan mientras un consentimiento las referencie; sus respuestas,
/// adjuntos y accesos sí se borran.
/// </summary>
public sealed class TasksTenantPurgeParticipant(TasksDbContext db) : ITenantPurgeParticipant
{
    public const string ServiceName = "Tasks";

    public string Service => ServiceName;

    /// <summary>Tablas con TenantId que se borran (sus hijas sin TenantId caen con ellas).</summary>
    public static IReadOnlyList<Type> PurgedEntities { get; } =
    [
        typeof(FormAccessChallenge),
        typeof(FormAccessSession),
        typeof(FormAccessGrant),
        typeof(FormParticipant),
        typeof(FormIntakeLink),
        typeof(FormIntakeDailyCounter),
        typeof(FormActionRun),
        typeof(FormAttachment),
        typeof(FormAnswerIndexEntry),
        typeof(FormFileScanVerdict),
        typeof(FormAuditEntry),
        typeof(FormRetentionTombstone),
        typeof(FormRequest),
        typeof(ConsentNoticeVersion),
        typeof(ConsentNotice),
        typeof(FormLibraryReview),
        typeof(FormTemplateVersion),
        typeof(FormTemplate),
        typeof(FormModuleSettings),
        typeof(TaskDependency),
        typeof(TaskActivity),
        typeof(TaskAttachment),
        typeof(TaskItem),
        typeof(WorkflowStatus),
        typeof(TaskSeries),
        typeof(TaskTemplate),
        typeof(ClientRequest),
        typeof(UserPermissionsProjection),
        typeof(RolePermissionsProjection),
        typeof(TenantPlanCodeProjection),
        typeof(CustomerDirectoryEntry),
        typeof(TenantBackfillState),
        typeof(CustomerAssignmentProjection),
        typeof(TenantTimeZoneProjection),
    ];

    /// <summary>Tablas con TenantId que no se borran, con su motivo.</summary>
    public static IReadOnlyDictionary<Type, string> RetainedEntities { get; } =
        new Dictionary<Type, string>
        {
            // Registro legal (consentimientos de formularios), decisión del dueño. CP-19: FormConsentRetentionJob le
            // quita IP y navegador al vencer el plazo.
            [typeof(FormConsentRecord)] = TenantPurgeLegalExceptions.LegalRecords,
        };

    /// <summary>De <see cref="PurgedEntities"/>: filas que quedan solo mientras un consentimiento conservado las referencie.</summary>
    public static IReadOnlyDictionary<Type, string> KeptWhileReferenced { get; } =
        new Dictionary<Type, string>
        {
            [typeof(FormRequest)] = "FK Restrict from FormConsentRecords.FormRequestId.",
            [typeof(ConsentNotice)] = "FK Restrict from FormConsentRecords.ConsentNoticeId.",
            [typeof(FormTemplateVersion)] = "FK Restrict from a kept FormRequest.",
            [typeof(FormTemplate)] = "FK Restrict from a kept FormTemplateVersion.",
        };

    public async Task<TenantPurgeOutcome> PurgeAsync(Guid tenantId, CancellationToken ct)
    {
        if (tenantId == PlatformTenant.Id)
            return new TenantPurgeOutcome(0);

        long deleted = 0;
        deleted += await PurgeFormsAsync(tenantId, ct);
        deleted += await PurgeTasksAsync(tenantId, ct);
        await StampRetainedConsentsAsync(tenantId, ct);

        deleted += await Delete(
            db.UserPermissionsProjections.IgnoreQueryFilters().Where(x => x.TenantId == tenantId),
            ct
        );
        deleted += await Delete(
            db.RolePermissionsProjections.IgnoreQueryFilters().Where(x => x.TenantId == tenantId),
            ct
        );
        deleted += await Delete(
            db.TenantPlanCodeProjections.IgnoreQueryFilters().Where(x => x.TenantId == tenantId),
            ct
        );
        deleted += await Delete(
            db.CustomerDirectoryEntries.IgnoreQueryFilters().Where(x => x.TenantId == tenantId),
            ct
        );
        deleted += await Delete(db.TenantBackfillStates.IgnoreQueryFilters().Where(x => x.TenantId == tenantId), ct);
        deleted += await Delete(
            db.CustomerAssignmentProjections.IgnoreQueryFilters().Where(x => x.TenantId == tenantId),
            ct
        );
        deleted += await Delete(
            db.Set<TenantTimeZoneProjection>().IgnoreQueryFilters().Where(x => x.TenantId == tenantId),
            ct
        );
        return new TenantPurgeOutcome(
            deleted,
            RetainedLegalExceptions: TenantPurgeLegalExceptions.CodesFor(ServiceName)
        );
    }

    // CP-19: marca la fecha de la purga en los consentimientos conservados. Idempotente.
    private Task<int> StampRetainedConsentsAsync(Guid tenantId, CancellationToken ct)
    {
        var now = DateTime.UtcNow;
        return db
            .FormConsentRecords.IgnoreQueryFilters()
            .Where(c => c.TenantId == tenantId && c.TenantPurgedAtUtc == null)
            .ExecuteUpdateAsync(s => s.SetProperty(c => c.TenantPurgedAtUtc, now), ct);
    }

    // Formularios: accesos, entregas y respuestas primero; luego solicitudes, avisos y plantillas sin consentimiento.
    private async Task<long> PurgeFormsAsync(Guid tenantId, CancellationToken ct)
    {
        var consents = db.FormConsentRecords.IgnoreQueryFilters().Where(c => c.TenantId == tenantId);
        var requests = db.FormRequests.IgnoreQueryFilters().Where(r => r.TenantId == tenantId);
        var submissions = db.FormSubmissions.Where(s => requests.Any(r => r.Id == s.FormRequestId));
        var revisions = db.FormSubmissionRevisions.Where(v => submissions.Any(s => s.Id == v.FormSubmissionId));

        long deleted = 0;
        deleted += await Delete(db.FormAccessChallenges.IgnoreQueryFilters().Where(x => x.TenantId == tenantId), ct);
        deleted += await Delete(db.FormAccessSessions.IgnoreQueryFilters().Where(x => x.TenantId == tenantId), ct);
        deleted += await Delete(db.FormAccessGrants.IgnoreQueryFilters().Where(x => x.TenantId == tenantId), ct);
        deleted += await Delete(db.FormParticipants.IgnoreQueryFilters().Where(x => x.TenantId == tenantId), ct);
        deleted += await Delete(db.FormIntakeLinks.IgnoreQueryFilters().Where(x => x.TenantId == tenantId), ct);
        deleted += await Delete(db.FormIntakeDailyCounters.IgnoreQueryFilters().Where(x => x.TenantId == tenantId), ct);
        deleted += await Delete(db.FormActionRuns.IgnoreQueryFilters().Where(x => x.TenantId == tenantId), ct);
        deleted += await Delete(db.Set<FormFieldComment>().Where(c => revisions.Any(v => v.Id == c.RevisionId)), ct);
        deleted += await revisions.ExecuteDeleteAsync(ct);
        deleted += await Delete(
            db.FormSensitiveAnswers.Where(a => submissions.Any(s => s.Id == a.FormSubmissionId)),
            ct
        );
        deleted += await Delete(db.FormAttachments.IgnoreQueryFilters().Where(x => x.TenantId == tenantId), ct);
        deleted += await submissions.ExecuteDeleteAsync(ct);
        deleted += await Delete(db.FormAnswerIndexEntries.IgnoreQueryFilters().Where(x => x.TenantId == tenantId), ct);
        deleted += await Delete(db.FormFileScanVerdicts.IgnoreQueryFilters().Where(x => x.TenantId == tenantId), ct);
        deleted += await Delete(db.FormAuditEntries.IgnoreQueryFilters().Where(x => x.TenantId == tenantId), ct);
        deleted += await Delete(db.FormRetentionTombstones.IgnoreQueryFilters().Where(x => x.TenantId == tenantId), ct);

        // Candidata a excepción legal: lo que un consentimiento referencia se queda.
        deleted += await requests.Where(r => !consents.Any(c => c.FormRequestId == r.Id)).ExecuteDeleteAsync(ct);
        deleted += await Delete(db.ConsentNoticeVersions.IgnoreQueryFilters().Where(x => x.TenantId == tenantId), ct);
        deleted += await Delete(
            db.ConsentNotices.IgnoreQueryFilters()
                .Where(n => n.TenantId == tenantId && !consents.Any(c => c.ConsentNoticeId == n.Id)),
            ct
        );
        deleted += await Delete(db.FormLibraryReviews.IgnoreQueryFilters().Where(x => x.TenantId == tenantId), ct);

        // Chequeo de FK cross-tenant: una versión o plantilla solo se borra si ninguna fila la referencia.
        var remainingRequests = db.FormRequests.IgnoreQueryFilters();
        deleted += await Delete(
            db.FormTemplateVersions.IgnoreQueryFilters()
                .Where(v => v.TenantId == tenantId && !remainingRequests.Any(r => r.FormTemplateVersionId == v.Id)),
            ct
        );
        // Chequeo de FK cross-tenant, igual que arriba.
        var remainingVersions = db.FormTemplateVersions.IgnoreQueryFilters();
        deleted += await Delete(
            db.FormTemplates.IgnoreQueryFilters()
                .Where(t => t.TenantId == tenantId && !remainingVersions.Any(v => v.FormTemplateId == t.Id)),
            ct
        );
        deleted += await Delete(db.FormModuleSettings.IgnoreQueryFilters().Where(x => x.TenantId == tenantId), ct);
        return deleted;
    }

    // Tareas con su actividad, adjuntos y relojes; plantillas, series, estados y solicitudes al cliente.
    private async Task<long> PurgeTasksAsync(Guid tenantId, CancellationToken ct)
    {
        var tasks = db.Tasks.IgnoreQueryFilters().Where(t => t.TenantId == tenantId);
        var templates = db.TaskTemplates.IgnoreQueryFilters().Where(t => t.TenantId == tenantId);
        var clientRequests = db.ClientRequests.IgnoreQueryFilters().Where(r => r.TenantId == tenantId);

        long deleted = 0;
        deleted += await Delete(db.TaskDependencies.IgnoreQueryFilters().Where(x => x.TenantId == tenantId), ct);
        deleted += await Delete(db.TaskActivities.IgnoreQueryFilters().Where(x => x.TenantId == tenantId), ct);
        deleted += await Delete(db.Set<TaskAttachment>().IgnoreQueryFilters().Where(x => x.TenantId == tenantId), ct);
        deleted += await Delete(db.Set<TaskTimer>().Where(x => tasks.Any(t => t.Id == x.TaskId)), ct);
        deleted += await tasks.ExecuteDeleteAsync(ct);
        deleted += await Delete(db.WorkflowStatuses.IgnoreQueryFilters().Where(x => x.TenantId == tenantId), ct);
        deleted += await Delete(db.TaskSeries.IgnoreQueryFilters().Where(x => x.TenantId == tenantId), ct);
        deleted += await Delete(
            db.Set<TaskTemplateStep>().Where(x => templates.Any(t => t.Id == x.TaskTemplateId)),
            ct
        );
        deleted += await Delete(
            db.Set<TaskTemplateAttachment>().Where(x => templates.Any(t => t.Id == x.TemplateId)),
            ct
        );
        deleted += await templates.ExecuteDeleteAsync(ct);
        deleted += await Delete(
            db.Set<ClientRequestDocument>().Where(x => clientRequests.Any(r => r.Id == x.ClientRequestId)),
            ct
        );
        deleted += await clientRequests.ExecuteDeleteAsync(ct);
        return deleted;
    }

    private static Task<int> Delete<T>(IQueryable<T> rows, CancellationToken ct) => rows.ExecuteDeleteAsync(ct);
}
