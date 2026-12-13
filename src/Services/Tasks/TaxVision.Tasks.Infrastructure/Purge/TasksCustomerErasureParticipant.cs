using BuildingBlocks.CustomerVisibility;
using BuildingBlocks.Messaging.CustomerIntegrationEvents;
using BuildingBlocks.Tenancy;
using Microsoft.EntityFrameworkCore;
using TaxVision.Tasks.Application.Activity;
using TaxVision.Tasks.ClientForms.Domain.Requests;
using TaxVision.Tasks.Domain.Activity;
using TaxVision.Tasks.Domain.Tasks;
using TaxVision.Tasks.Domain.ValueObjects;
using TaxVision.Tasks.Infrastructure.Persistence;

namespace TaxVision.Tasks.Infrastructure.Purge;

/// <summary>
/// PB-07: borra los formularios del cliente borrado (respuestas, revisiones, adjuntos, accesos y ejecuciones) y sus
/// pedidos de documentos; deja sus tareas en el tablero sin vínculo ni textos que lo nombren. Los consentimientos se
/// conservan (registro legal) sin IP ni navegador, y con ellos la solicitud que referencian, sin mensajes. Los
/// participantes externos vinculados quedan sin nombre, correo ni teléfono. El historial de las tareas pierde los
/// títulos, motivos e ids que lo nombran. Los binarios son del cliente en CloudStorage y los borra ese servicio.
/// </summary>
public sealed class TasksCustomerErasureParticipant(TasksDbContext db) : ICustomerErasureParticipant
{
    public const string NeutralTitle = "Client task";
    public const string ErasedEmail = "erased@erased.invalid";
    public const string RetainedConsentRecords = "FormConsentRecords";

    public string Service => TasksTenantPurgeParticipant.ServiceName;

    public async Task<CustomerErasureOutcome> EraseAsync(Guid tenantId, Guid customerId, CancellationToken ct)
    {
        if (tenantId == PlatformTenant.Id || tenantId == Guid.Empty || customerId == Guid.Empty)
            return new CustomerErasureOutcome(0, 0, Retained: [RetainedConsentRecords]);

        var (formsAnonymized, formsDeleted) = await EraseFormsAsync(tenantId, customerId, ct);
        var (tasksAnonymized, tasksDeleted) = await EraseTasksAsync(tenantId, customerId, ct);

        long deleted = formsDeleted + tasksDeleted;
        deleted += await db
            .CustomerDirectoryEntries.IgnoreQueryFilters()
            .Where(e => e.TenantId == tenantId && e.CustomerId == customerId)
            .ExecuteDeleteAsync(ct);
        // Deja la marca de borrado: un snapshot de asignaciones tardío no lo vuelve a crear.
        deleted += await CustomerAssignmentErasure.ForgetCustomerAsync(db, tenantId, customerId, ct);

        return new CustomerErasureOutcome(
            formsAnonymized + tasksAnonymized,
            deleted,
            Retained: [RetainedConsentRecords]
        );
    }

    private async Task<(long Anonymized, long Deleted)> EraseFormsAsync(
        Guid tenantId,
        Guid customerId,
        CancellationToken ct
    )
    {
        var participantIds = await db
            .FormParticipants.IgnoreQueryFilters()
            .Where(p => p.TenantId == tenantId && p.LinkedCustomerId == customerId)
            .Select(p => p.Id)
            .ToListAsync(ct);
        var requestIds = await db
            .FormRequests.IgnoreQueryFilters()
            .Where(r =>
                r.TenantId == tenantId
                && (
                    r.CustomerId == customerId
                    || r.LinkBlockedCustomerId == customerId
                    || (r.ParticipantId != null && participantIds.Contains(r.ParticipantId.Value))
                )
            )
            .Select(r => r.Id)
            .ToListAsync(ct);

        var submissions = db.FormSubmissions.Where(s => requestIds.Contains(s.FormRequestId)).Select(s => s.Id);
        var revisions = db
            .FormSubmissionRevisions.Where(v => submissions.Contains(v.FormSubmissionId))
            .Select(v => v.Id);
        var grants = db
            .FormAccessGrants.IgnoreQueryFilters()
            .Where(g => g.TenantId == tenantId && requestIds.Contains(g.FormRequestId));

        long deleted = 0;
        deleted += await db.Set<FormFieldComment>().Where(c => revisions.Contains(c.RevisionId)).ExecuteDeleteAsync(ct);
        deleted += await db
            .FormSubmissionRevisions.Where(v => submissions.Contains(v.FormSubmissionId))
            .ExecuteDeleteAsync(ct);
        deleted += await db
            .FormSensitiveAnswers.Where(a => submissions.Contains(a.FormSubmissionId))
            .ExecuteDeleteAsync(ct);
        deleted += await db
            .FormAttachments.IgnoreQueryFilters()
            .Where(a => a.TenantId == tenantId && submissions.Contains(a.FormSubmissionId))
            .ExecuteDeleteAsync(ct);
        deleted += await db.FormSubmissions.Where(s => requestIds.Contains(s.FormRequestId)).ExecuteDeleteAsync(ct);
        deleted += await db
            .FormAnswerIndexEntries.IgnoreQueryFilters()
            .Where(e =>
                e.TenantId == tenantId
                && (
                    requestIds.Contains(e.FormRequestId)
                    || e.CustomerId == customerId
                    || (e.ParticipantId != null && participantIds.Contains(e.ParticipantId.Value))
                )
            )
            .ExecuteDeleteAsync(ct);
        deleted += await db
            .FormAccessChallenges.IgnoreQueryFilters()
            .Where(c => c.TenantId == tenantId && c.GrantId != null && grants.Any(g => g.Id == c.GrantId))
            .ExecuteDeleteAsync(ct);
        deleted += await db
            .FormAccessSessions.IgnoreQueryFilters()
            .Where(s =>
                s.TenantId == tenantId
                && (requestIds.Contains(s.FormRequestId) || participantIds.Contains(s.ParticipantId))
            )
            .ExecuteDeleteAsync(ct);
        deleted += await grants.ExecuteDeleteAsync(ct);
        deleted += await db
            .FormActionRuns.IgnoreQueryFilters()
            .Where(r =>
                r.TenantId == tenantId && (requestIds.Contains(r.FormRequestId) || r.ExistingCustomerId == customerId)
            )
            .ExecuteDeleteAsync(ct);

        // El consentimiento es registro legal: queda sin IP ni navegador, y retiene su solicitud (FK Restrict).
        long anonymized = await db
            .FormConsentRecords.IgnoreQueryFilters()
            .Where(c =>
                c.TenantId == tenantId
                && (
                    requestIds.Contains(c.FormRequestId)
                    || c.CustomerId == customerId
                    || (c.ParticipantId != null && participantIds.Contains(c.ParticipantId.Value))
                )
                && (c.ClientIp != string.Empty || c.UserAgent != string.Empty)
            )
            .ExecuteUpdateAsync(
                s => s.SetProperty(c => c.ClientIp, string.Empty).SetProperty(c => c.UserAgent, string.Empty),
                ct
            );
        var consents = db.FormConsentRecords.IgnoreQueryFilters().Where(c => c.TenantId == tenantId);
        deleted += await db
            .FormRequests.IgnoreQueryFilters()
            .Where(r =>
                r.TenantId == tenantId && requestIds.Contains(r.Id) && !consents.Any(c => c.FormRequestId == r.Id)
            )
            .ExecuteDeleteAsync(ct);
        anonymized += await db
            .FormRequests.IgnoreQueryFilters()
            .Where(r =>
                r.TenantId == tenantId
                && requestIds.Contains(r.Id)
                && (
                    r.MessageToClient != null
                    || r.CompletionNote != null
                    || r.CancelNote != null
                    || r.LinkBlockedReason != null
                )
            )
            .ExecuteUpdateAsync(
                s =>
                    s.SetProperty(r => r.MessageToClient, (string?)null)
                        .SetProperty(r => r.CompletionNote, (string?)null)
                        .SetProperty(r => r.CancelNote, (string?)null)
                        .SetProperty(r => r.LinkBlockedReason, (string?)null),
                ct
            );
        anonymized += await db
            .FormAuditEntries.IgnoreQueryFilters()
            .Where(a =>
                a.TenantId == tenantId
                && a.FormRequestId != null
                && requestIds.Contains(a.FormRequestId.Value)
                && (a.IpAddress != null || a.UserAgent != null || a.DetailsJson != null)
            )
            .ExecuteUpdateAsync(
                s =>
                    s.SetProperty(a => a.IpAddress, (string?)null)
                        .SetProperty(a => a.UserAgent, (string?)null)
                        .SetProperty(a => a.DetailsJson, (string?)null),
                ct
            );
        // El participante vinculado lo referencian solicitudes y consentimientos conservados: queda sin datos.
        anonymized += await db
            .FormParticipants.IgnoreQueryFilters()
            .Where(p =>
                p.TenantId == tenantId
                && participantIds.Contains(p.Id)
                && (p.Email != ErasedEmail || p.FullName != null || p.PhoneE164 != null)
            )
            .ExecuteUpdateAsync(
                s =>
                    s.SetProperty(p => p.Email, ErasedEmail)
                        .SetProperty(p => p.FullName, (string?)null)
                        .SetProperty(p => p.PhoneE164, (string?)null)
                        .SetProperty(p => p.LostReason, (string?)null),
                ct
            );
        return (anonymized, deleted);
    }

    private async Task<(long Anonymized, long Deleted)> EraseTasksAsync(
        Guid tenantId,
        Guid customerId,
        CancellationToken ct
    )
    {
        var title = TaskTitle.Create(NeutralTitle).Value;
        var tasks = await db
            .Tasks.IgnoreQueryFilters()
            .Where(t => t.TenantId == tenantId && t.Reference.CustomerId == customerId)
            .ToListAsync(ct);
        var taskIds = tasks.Select(t => t.Id).ToList();

        long anonymized = 0;
        foreach (var task in tasks)
        {
            if (task.ForgetCustomer(customerId, title))
                anonymized++;
        }
        anonymized += await EraseActivityAsync(tenantId, customerId, taskIds, ct);

        long deleted = 0;
        deleted += await db.Set<TaskAttachment>()
            .IgnoreQueryFilters()
            .Where(a => a.TenantId == tenantId && taskIds.Contains(a.TaskId))
            .ExecuteDeleteAsync(ct);
        var clientRequests = db
            .ClientRequests.IgnoreQueryFilters()
            .Where(r => r.TenantId == tenantId && r.CustomerId == customerId)
            .Select(r => r.Id);
        deleted += await db.Set<Domain.ClientRequests.ClientRequestDocument>()
            .Where(d => clientRequests.Contains(d.ClientRequestId))
            .ExecuteDeleteAsync(ct);
        deleted += await db
            .ClientRequests.IgnoreQueryFilters()
            .Where(r => r.TenantId == tenantId && r.CustomerId == customerId)
            .ExecuteDeleteAsync(ct);
        return (anonymized, deleted);
    }

    // Detalles del historial que pueden nombrar al cliente: textos libres, títulos de sus tareas y su id.
    private static readonly TaskActivityKind[] LinkKinds =
    [
        TaskActivityKind.SubtaskAdded,
        TaskActivityKind.DependencyAdded,
        TaskActivityKind.DependencyRemoved,
    ];

    private async Task<long> EraseActivityAsync(
        Guid tenantId,
        Guid customerId,
        List<Guid> taskIds,
        CancellationToken ct
    )
    {
        var customerText = customerId.ToString();
        var activities = await db
            .TaskActivities.IgnoreQueryFilters()
            .Where(a =>
                a.TenantId == tenantId
                && a.DataJson != null
                && (taskIds.Contains(a.TaskId) || a.DataJson.Contains(customerText) || LinkKinds.Contains(a.Kind))
            )
            .ToListAsync(ct);

        long anonymized = 0;
        foreach (var activity in activities)
        {
            var data = TaskActivityData.Read(activity.DataJson).ToDictionary();
            var linked =
                taskIds.Contains(activity.TaskId)
                || (
                    (data.GetValueOrDefault("subtaskId") ?? data.GetValueOrDefault("dependsOnTaskId")) is { } other
                    && Guid.TryParse(other, out var otherId)
                    && taskIds.Contains(otherId)
                );
            if (linked)
            {
                data.Remove("title");
                data.Remove("reason");
            }
            foreach (
                var key in data.Where(p => string.Equals(p.Value, customerText, StringComparison.OrdinalIgnoreCase))
                    .Select(p => p.Key)
                    .ToList()
            )
                data.Remove(key);

            if (activity.ReplaceDataForErasure(TaskActivityData.Write(data)))
                anonymized++;
        }
        return anonymized;
    }
}
