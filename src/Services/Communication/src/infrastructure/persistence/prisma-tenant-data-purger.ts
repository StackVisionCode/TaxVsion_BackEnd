import type { Prisma, PrismaClient } from '@prisma/client';
import type { IntegrationEvent } from '../../contracts/events/integration-event.js';
import { TenantPurgeEventTypes } from '../../contracts/events/tenant-purge-events.js';
import type { TenantDataPurger, TenantPurgeResult } from '../../application/ports/tenant-data-purger.js';
import { outboxRowOf } from './prisma-outbox-publisher.js';

type Where = Record<string, unknown>;

export interface TenantPurgeStep {
  readonly model: Prisma.ModelName;
  /** Filtro además del `TenantId`; por defecto, solo el `TenantId`. */
  readonly where?: (tenantId: string) => Where;
}

/**
 * V2-F5-L11: tablas que se borran al purgar una oficina, hijas antes que padres (FK con cascada, pero el conteo
 * del acuse es por tabla). Los binarios (`*FileId`) no se tocan: los purga CloudStorage.
 * `TenantPurgeSchemaCoverageTests` exige que toda tabla con TenantId esté aquí o en `TENANT_PURGE_RETAINED`.
 */
export const TENANT_PURGE_STEPS: readonly TenantPurgeStep[] = [
  // Chat
  { model: 'MessageLink' },
  { model: 'MessageReceipt' },
  { model: 'MessageReaction' },
  { model: 'MessageEdit' },
  { model: 'AttachmentTracking' },
  { model: 'AttachmentUploadReservation' },
  { model: 'Message' },
  { model: 'ConversationParticipant' },
  { model: 'ConversationAudit' },
  { model: 'SupportTicket' },
  { model: 'Conversation' },
  // Llamadas, reuniones y grabaciones
  { model: 'CallParticipant' },
  { model: 'Call' },
  { model: 'MeetingInvitation' },
  { model: 'MeetingParticipant' },
  { model: 'MeetingEventLog' },
  { model: 'Meeting' },
  { model: 'TranscriptArtifact' },
  { model: 'RecordingSession' },
  // Avisos, uso y analítica
  { model: 'NotificationEntry' },
  { model: 'CommunicationAnalyticsSnapshot' },
  { model: 'TenantCallUsage' },
  { model: 'QuotaReservation' },
  { model: 'QuotaCounter' },
  // Proyecciones de otros servicios
  { model: 'UserPermissionsProjection' },
  { model: 'RolePermissionsProjection' },
  { model: 'UserDirectoryEntry' },
  { model: 'CustomerDirectoryEntry' },
  { model: 'CustomerPreparerAssignment' },
  { model: 'CustomerAssignmentProjection' },
  { model: 'CustomerPortalAccount' },
  // Configuración de la oficina
  { model: 'UserCommunicationPreferences' },
  { model: 'TenantCommunicationSettings' },
  { model: 'TenantCommunicationConstraints' },
  { model: 'TenantCommunicationLimits' },
  { model: 'TenantTimeZoneProjection' },
  { model: 'ConfigurationAudit' },
  // Técnicas con datos de la oficina
  { model: 'IdempotencyRecord' },
  // Los acuses de purga se conservan: solo llevan ids y conteos, y un reintento no debe borrar uno pendiente.
  { model: 'OutboxMessage', where: () => ({ NOT: { EventType: TenantPurgeEventTypes.StepCompleted } }) },
];

/** Tablas con TenantId que la purga conserva, con su motivo. */
export const TENANT_PURGE_RETAINED: readonly { readonly model: Prisma.ModelName; readonly reason: string }[] =
  [
    {
      model: 'ProcessedEvent',
      reason: 'Inbox de idempotencia: solo ids y tipo de evento; lo limpia la retención global.',
    },
    // Auditoría de la oficina (office_audit_records), decisión del dueño.
    {
      model: 'RecordingConsentEvent',
      reason: 'Office audit: recording consent answers of meeting and call participants.',
    },
  ];

/** Margen de la transacción: una oficina grande puede tener muchos mensajes. */
const PURGE_TIMEOUT_MS = 10 * 60_000;

type DeleteManyDelegate = { deleteMany(args: { where: Where }): Promise<{ count: number }> };

export class PrismaTenantDataPurger implements TenantDataPurger {
  constructor(private readonly prisma: PrismaClient) {}

  async purge(
    tenantId: string,
    ack: (result: TenantPurgeResult) => IntegrationEvent,
  ): Promise<TenantPurgeResult> {
    return this.prisma.$transaction(
      async (tx) => {
        let deletedRecords = 0;
        for (const step of TENANT_PURGE_STEPS) {
          const delegate = delegateOf(tx, step.model);
          const result = await delegate.deleteMany({
            where: { ...step.where?.(tenantId), TenantId: tenantId },
          });
          deletedRecords += result.count;
        }
        // Guardar antes de publicar: el acuse sale por el outbox con el borrado.
        await tx.outboxMessage.create({ data: outboxRowOf(ack({ deletedRecords })) });
        return { deletedRecords };
      },
      { timeout: PURGE_TIMEOUT_MS, maxWait: 10_000 },
    );
  }
}

function delegateOf(tx: Prisma.TransactionClient, model: Prisma.ModelName): DeleteManyDelegate {
  const name = model.charAt(0).toLowerCase() + model.slice(1);
  const delegate = (tx as unknown as Record<string, DeleteManyDelegate | undefined>)[name];
  if (!delegate) throw new Error(`Prisma has no delegate for ${model}`);
  return delegate;
}
