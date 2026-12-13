import { RecordingScope } from '../../../domain/recording/recording-session-state.js';
import { diagnoseRecording, lifecycleFrom, recomposeRecording } from '../../../application/use-cases/recording-lifecycle.js';
import type { FastifyInstance } from 'fastify';
import { z } from 'zod';
import { CommunicationPermissions, PlatformPermissions } from '../../../domain/shared/permissions.js';
import { requirePlatformPermission } from '../require-platform-permission.js';
import { requireCustomerTenant } from '../require-customer-tenant.js';
import { MEETING_SOUNDS_POLICIES } from '../../../domain/settings/technical-limits.js';
import { ConfigurationAuditScope } from '../../../domain/settings/configuration-audit.js';
import { getPlatformSettings, updatePlatformSettings } from '../../../application/use-cases/platform-settings-use-cases.js';
import { getTenantConstraints, updateTenantConstraints } from '../../../application/use-cases/tenant-constraints-use-cases.js';
import { listConfigurationAudit } from '../../../application/use-cases/configuration-audit-queries.js';
import { redeclareFileSources, RedeclareKinds } from '../../../application/use-cases/redeclare-file-sources.js';
import type { AppContainer } from '../../../infrastructure/container.js';
import { errorBody } from '../../../domain/shared/result.js';
import { authenticatedPrincipal } from '../authenticated-principal.js';
import { operatorOf } from '../platform-operator-of.js';
import type { ConfigurationChange } from '../../../domain/settings/configuration-change.js';

const PositiveInt = z.number().int().positive();
const OptionalPositiveInt = PositiveInt.nullable().optional();

const PlatformPatchBody = z.object({
  maxMeetingDurationMinutes: PositiveInt.optional(),
  defaultMeetingDurationMinutes: PositiveInt.optional(),
  defaultMaxParticipants: PositiveInt.optional(),
  meshMaxParticipants: PositiveInt.optional(),
  disconnectGraceSeconds: PositiveInt.optional(),
  scheduledMeetingExpiryHours: PositiveInt.optional(),
  emptyMeetingEndMinutes: PositiveInt.optional(),
  dominantSpeakerMaxPerSecond: PositiveInt.optional(),
  guestsAllowed: z.boolean().optional(),
  ringingTimeoutSeconds: PositiveInt.optional(),
  recordingConsentTimeoutMeetingSeconds: PositiveInt.optional(),
  recordingConsentTimeoutCallSeconds: PositiveInt.optional(),
  maxRecordingMinutesMeeting: PositiveInt.optional(),
  maxRecordingMinutesAudioCall: PositiveInt.optional(),
  maxRecordingMinutesVideoCall: PositiveInt.optional(),
  invitationMinTtlHours: PositiveInt.optional(),
  invitationExpiryGraceHours: z.number().int().min(0).optional(),
  internalGroupsEnabled: z.boolean().optional(),
  meetingChatAttachmentsPerMinute: PositiveInt.optional(),
  meetingChatAttachmentsPerMeeting: PositiveInt.optional(),
  maxReactionsPerMessage: PositiveInt.optional(),
  // F8: ventana de edición por tipo de chat (0 = no se edita) y tope de ediciones; el rango lo valida el dominio.
  chatEditWindowMinutesDirect: z.number().int().min(0).optional(),
  chatEditWindowMinutesGroup: z.number().int().min(0).optional(),
  chatEditWindowMinutesSupport: z.number().int().min(0).optional(),
  chatEditWindowMinutesMeeting: z.number().int().min(0).optional(),
  chatMaxEditsPerMessage: PositiveInt.optional(),
  meetingSoundsPolicy: z.enum(MEETING_SOUNDS_POLICIES).optional(),
  transcriptDefaultLanguage: z.string().min(2).max(16).optional(),
  outboxRetentionDays: PositiveInt.optional(),
  processedEventRetentionDays: PositiveInt.optional(),
  idempotencyRetentionDays: PositiveInt.optional(),
  // F4: politica de media (rangos exactos en el dominio).
  qualitySampleIntervalSeconds: z.number().int().min(0).optional(),
  qualityExcellentRttMs: z.number().int().min(0).optional(),
  qualityGoodRttMs: z.number().int().min(0).optional(),
  qualityUnstableRttMs: z.number().int().min(0).optional(),
  qualityExcellentLossPct: z.number().int().min(0).optional(),
  qualityGoodLossPct: z.number().int().min(0).optional(),
  qualityUnstableLossPct: z.number().int().min(0).optional(),
  qualityExcellentJitterMs: z.number().int().min(0).optional(),
  qualityGoodJitterMs: z.number().int().min(0).optional(),
  qualityUnstableJitterMs: z.number().int().min(0).optional(),
  qualityUpgradeSamples: z.number().int().min(0).optional(),
  qualityPoorSustainedSamples: z.number().int().min(0).optional(),
  qualityRecoverySamples: z.number().int().min(0).optional(),
  cameraMaxWidth: z.number().int().min(0).optional(),
  cameraMaxHeight: z.number().int().min(0).optional(),
  cameraMaxFps: z.number().int().min(0).optional(),
  meshCameraMaxWidth: z.number().int().min(0).optional(),
  meshCameraMaxHeight: z.number().int().min(0).optional(),
  meshCameraMaxFps: z.number().int().min(0).optional(),
  screenMaxWidth: z.number().int().min(0).optional(),
  screenMaxHeight: z.number().int().min(0).optional(),
  screenMaxFps: z.number().int().min(0).optional(),
  screenVideoMaxFps: z.number().int().min(0).optional(),
  screenBitrateKbps: z.number().int().min(0).optional(),
  screenHighBitrateKbps: z.number().int().min(0).optional(),
  audioMaxAverageBitrateKbps: z.number().int().min(0).optional(),
  muteReleasesHardwareMinutes: z.number().int().min(0).optional(),
  soundsVolumePct: z.number().int().min(0).optional(),
  soundsRepeatGapMs: z.number().int().min(0).optional(),
  sfuMaxIncomingBitrateKbps: z.number().int().min(0).optional(),
  sfuStatsSampleSeconds: z.number().int().min(0).optional(),
  cameraMaxBitrateKbps: z.number().int().min(0).optional(),
  clientRecordingAudioKbps: z.number().int().min(0).optional(),
  opusFecEnabled: z.boolean().optional(),
  opusDtxEnabled: z.boolean().optional(),
  audioEchoCancellationDefault: z.boolean().optional(),
  audioNoiseSuppressionDefault: z.boolean().optional(),
  audioAutoGainControlDefault: z.boolean().optional(),
  clientsCanShareScreen: z.boolean().optional(),
  screenAudioAllowed: z.boolean().optional(),
  echoDetectionEnabled: z.boolean().optional(),
  echoMuteOnDetect: z.boolean().optional(),
  // F5 (D-50): reacciones del meeting (rangos y catalogo validados en el dominio).
  reactionsEnabled: z.boolean().optional(),
  reactionDurationSeconds: z.number().int().min(0).optional(),
  reactionsPerUserPer10s: z.number().int().min(0).optional(),
  reactionsPerMeetingPerMinute: z.number().int().min(0).optional(),
  meetingReactionCatalog: z.array(z.string().min(1).max(16)).max(30).optional(),
  // F6: recordatorio (0 = apagado) y sala de espera para guests.
  meetingReminderMinutesBefore: z.number().int().min(0).optional(),
  // F7: grabación server-side, límites, composición, retención de pistas y notas de voz (rangos en el dominio).
  serverSideRecordingEnabled: z.boolean().optional(),
  recordingLimitWarningMinutes: z.number().int().min(0).optional(),
  recordingLimitToleranceSeconds: z.number().int().min(0).optional(),
  recordingCompositionWidth: z.number().int().min(0).optional(),
  recordingCompositionHeight: z.number().int().min(0).optional(),
  recordingCompositionFps: z.number().int().min(0).optional(),
  recordingCompositionVideoKbps: z.number().int().min(0).optional(),
  recordingCompositionAudioKbps: z.number().int().min(0).optional(),
  recordingCompositionFormat: z.enum(['mp4', 'webm']).optional(),
  recordingCaptureSpatialLayer: z.number().int().min(0).optional(),
  recordingTracksRetentionDays: z.number().int().min(0).optional(),
  voiceNoteTranscriptEnabled: z.boolean().optional(),
  voiceNoteTranscriptMaxSeconds: z.number().int().min(0).optional(),
  transcriptWorkerTimeoutFactorPct: z.number().int().min(0).optional(),
  recordingAvailabilityTimeoutMinutes: z.number().int().min(0).optional(),
  // F10 (ADD-08): zona de analítica (IANA) y retenciones; null apaga la purga del histórico.
  analyticsTimeZone: z.string().min(1).max(64).optional(),
  analyticsRetentionDays: z.number().int().min(0).optional(),
  callsRetentionDays: z.number().int().min(0).nullable().optional(),
  meetingsRetentionDays: z.number().int().min(0).nullable().optional(),
  invitationsRetentionDays: z.number().int().min(0).nullable().optional(),
  // Retención de mensajes y grabaciones y purga automática, para todas las oficinas.
  messageRetentionDays: z.number().int().min(0).optional(),
  recordingRetentionDays: z.number().int().min(0).optional(),
  purgeEnabled: z.boolean().optional(),
  // D-11: simulación de la purga (cuenta y registra, no borra).
  purgeDryRun: z.boolean().optional(),
  // D-72: si las oficinas gestionan su propia retención.
  retentionManagedByTenant: z.boolean().optional(),
});

const ConstraintsPatchBody = z.object({
  maxMeetingParticipants: OptionalPositiveInt,
  maxMeetingDurationMinutes: OptionalPositiveInt,
  maxRecordingMinutesMeeting: OptionalPositiveInt,
  maxRecordingMinutesAudioCall: OptionalPositiveInt,
  maxRecordingMinutesVideoCall: OptionalPositiveInt,
  recordingAllowed: z.boolean().nullable().optional(),
  guestsAllowed: z.boolean().nullable().optional(),
  // Excepción de retención de esta oficina (null = vuelve a la global).
  messageRetentionDays: OptionalPositiveInt,
  recordingRetentionDays: OptionalPositiveInt,
  purgeEnabled: z.boolean().nullable().optional(),
  // D-72 (null = vuelve a la global).
  retentionManagedByTenant: z.boolean().nullable().optional(),
  notes: z.string().max(512).nullable().optional(),
});

const TenantParams = z.object({ tenantId: z.string().uuid() });

const AuditQuery = z.object({
  tenantId: z.string().uuid().optional(),
  scope: z.enum([
    ConfigurationAuditScope.Platform,
    ConfigurationAuditScope.TenantConstraints,
    ConfigurationAuditScope.TenantSettings,
    ConfigurationAuditScope.UserPreferences,
  ]).optional(),
  skip: z.coerce.number().int().min(0).default(0),
  take: z.coerce.number().int().min(1).max(200).default(50),
});

type Defined<T> = { [K in keyof T]?: Exclude<T[K], undefined> };

/** Zod deja `undefined` en las claves ausentes; el dominio solo acepta claves presentes. */
function stripUndefined<T extends object>(body: T): Defined<T> {
  return Object.fromEntries(Object.entries(body).filter(([, v]) => v !== undefined)) as Defined<T>;
}

/** Foto antes/después del registro del operador: solo las claves que cambiaron. */
function changeSnapshots(changes: readonly ConfigurationChange[]): { before: object; after: object } {
  return {
    before: Object.fromEntries(changes.map((c) => [c.key, c.oldValue])),
    after: Object.fromEntries(changes.map((c) => [c.key, c.newValue])),
  };
}

const RecomposeParams = z.object({ scope: z.enum(['Meeting', 'Call']), id: z.string().uuid() });
// Motivo opcional de una reparación; sin cuerpo vale como sin motivo.
const ReasonBody = z.object({ reason: z.string().max(2000).optional() }).default({});
// D-71: una reunión puede tener varias grabaciones; sin número se toma la más reciente.
const RecordingSequenceQuery = z.object({ sequence: z.coerce.number().int().positive().optional() });
// Backfill de la biblioteca de archivos: dryRun salvo que se pida lo contrario.
const RedeclareQuery = z.object({
  tenantId: z.string().uuid(),
  kind: z.enum(RedeclareKinds),
  dryRun: z.enum(['true', 'false']).default('true'),
});

export async function registerAdminSettingsRoutes(app: FastifyInstance, container: AppContainer): Promise<void> {
  // Biblioteca de archivos: vuelve a declarar en CloudStorage el origen de los archivos de una oficina.
  app.post('/communication/admin/files/redeclare-sources', { preHandler: [app.authenticate] }, async (request, reply) => {
    const principal = request.principal;
    if (!principal) return reply.code(401).send({ code: 'Auth.Unauthenticated', message: 'Authentication required.' });
    const denied = await requirePlatformPermission(principal, PlatformPermissions.OperationsRepair, container);
    if (denied) return reply.code(denied.status).send(denied.body);
    const query = RedeclareQuery.safeParse(request.query);
    if (!query.success) {
      return reply
        .code(400)
        .send({ code: 'Communication.Files.InvalidRedeclare', message: `tenantId (GUID) and kind (${RedeclareKinds.join(', ')}) are required.` });
    }
    const reason = ReasonBody.parse(request.body).reason ?? null;
    const result = await redeclareFileSources(
      { tenantId: query.data.tenantId, kind: query.data.kind, dryRun: query.data.dryRun === 'true', correlationId: request.id },
      container,
    );
    // Conteos, nunca ids de archivos.
    await container.operatorAudit.record(operatorOf(request, principal), {
      action: 'communication.repair.file_sources_redeclared',
      resourceType: 'CommunicationFileSources',
      resourceId: query.data.tenantId,
      targetTenantId: query.data.tenantId,
      reason,
      after: { kind: query.data.kind, dryRun: result.dryRun, scanned: result.scanned, declared: result.declared },
    });
    return reply.send(result);
  });

  // Soporte: estado de la grabación aquí y en el recorder antes de decidir un recompose.
  app.get('/communication/admin/recordings/:scope/:id', { preHandler: [app.authenticate] }, async (request, reply) => {
    const principal = request.principal;
    if (!principal) return reply.code(401).send({ code: 'Auth.Unauthenticated', message: 'Authentication required.' });
    const denied = await requirePlatformPermission(principal, CommunicationPermissions.PlatformManage, container);
    if (denied) return reply.code(denied.status).send(denied.body);
    const params = RecomposeParams.parse(request.params);
    const scope = params.scope === 'Call' ? RecordingScope.Call : RecordingScope.Meeting;
    const latest = await container.recordingSessions.findLatestByScopeAnyTenant(scope, params.id);
    if (!latest) return reply.code(404).send({ code: 'Recording.NotFound', message: 'Recording not found.' });
    // Todas las grabaciones de la reunión o llamada, de la primera a la última.
    const tenantId = latest.toSnapshot().tenantId;
    const sessions = await container.recordingSessions.listByScope(tenantId, scope, params.id);
    const recordings = [];
    for (const session of sessions) recordings.push(await diagnoseRecording(session, { capture: container.capture }));
    // Lectura sensible de metadatos: solo cuántas grabaciones, sin URLs, nombres ni claves.
    await container.operatorAudit.record(operatorOf(request, principal), {
      action: 'communication.recording_diagnosed',
      resourceType: params.scope,
      resourceId: params.id,
      targetTenantId: tenantId,
      isSensitiveRead: true,
      after: { recordings: recordings.length },
    });
    return reply.send({ scope: params.scope, scopeId: params.id, recordings });
  });

  // F7 (contrato 9.6): recomponer una grabacion server-side desde las pistas del recorder (soporte).
  app.post('/communication/admin/recordings/:scope/:id/recompose', { preHandler: [app.authenticate] }, async (request, reply) => {
    const principal = request.principal;
    if (!principal) return reply.code(401).send({ code: 'Auth.Unauthenticated', message: 'Authentication required.' });
    const denied = await requirePlatformPermission(principal, PlatformPermissions.OperationsRepair, container);
    if (denied) return reply.code(denied.status).send(denied.body);
    const params = RecomposeParams.parse(request.params);
    const { sequence } = RecordingSequenceQuery.parse(request.query);
    // Motivo opcional del operador para la auditoría.
    const reason = ReasonBody.parse(request.body).reason ?? null;
    const scope = params.scope === 'Call' ? RecordingScope.Call : RecordingScope.Meeting;
    const session = await container.recordingSessions.findLatestByScopeAnyTenant(scope, params.id);
    const lifecycle = lifecycleFrom({ ...container, emitter: container.emitter });
    if (!session || !lifecycle) return reply.code(404).send({ code: 'Recording.NotFound', message: 'Recording not found.' });
    const tenantId = session.toSnapshot().tenantId;
    const result = await recomposeRecording(
      { tenantId, scope, scopeId: params.id, correlationId: request.id, sequence },
      lifecycle,
    );
    if (!result.isSuccess) {
      const status = result.error.code === 'Recording.NotFound' ? 404 : result.error.code === 'Recording.RecorderUnavailable' ? 503 : 409;
      return reply.code(status).send(errorBody(result.error));
    }
    const recomposed =
      sequence === undefined
        ? session
        : ((await container.recordingSessions.listByScope(tenantId, scope, params.id)).find((s) => s.sequence === sequence) ?? session);
    await container.operatorAudit.record(operatorOf(request, principal), {
      action: 'communication.recording_recomposed',
      resourceType: 'RecordingSession',
      resourceId: recomposed.id,
      targetTenantId: tenantId,
      reason,
      after: { scope: params.scope, scopeId: params.id, sequence: recomposed.sequence },
    });
    return reply.code(202).send();
  });

  app.get('/communication/admin/platform-settings', { preHandler: [app.authenticate] }, async (request, reply) => {
    const denied = await requirePlatformPermission(authenticatedPrincipal(request), CommunicationPermissions.PlatformManage, container);
    if (denied) return reply.code(denied.status).send(denied.body);
    return reply.send(await getPlatformSettings(container));
  });

  app.put('/communication/admin/platform-settings', { preHandler: [app.authenticate] }, async (request, reply) => {
    const principal = authenticatedPrincipal(request);
    const denied = await requirePlatformPermission(principal, CommunicationPermissions.PlatformManage, container);
    if (denied) return reply.code(denied.status).send(denied.body);
    const patch = stripUndefined(PlatformPatchBody.parse(request.body));
    const result = await updatePlatformSettings(
      { actorUserId: principal.userId, correlationId: request.id, patch },
      { ...container, emitter: container.emitter },
    );
    if (!result.isSuccess) return reply.code(400).send(errorBody(result.error));
    const { changes, ...view } = result.value;
    if (changes.length > 0) {
      await container.operatorAudit.record(operatorOf(request, principal), {
        action: 'communication.platform_settings_updated',
        resourceType: 'CommunicationPlatformSettings',
        resourceId: 'platform',
        ...changeSnapshots(changes),
      });
    }
    return reply.send(view);
  });

  app.get('/communication/admin/tenants/:tenantId/constraints', { preHandler: [app.authenticate] }, async (request, reply) => {
    const denied = await requirePlatformPermission(authenticatedPrincipal(request), CommunicationPermissions.ConstraintsManage, container);
    if (denied) return reply.code(denied.status).send(denied.body);
    const params = TenantParams.parse(request.params);
    const missing = await requireCustomerTenant(params.tenantId, container);
    if (missing) return reply.code(missing.status).send(missing.body);
    return reply.send(await getTenantConstraints(params.tenantId, container));
  });

  app.put('/communication/admin/tenants/:tenantId/constraints', { preHandler: [app.authenticate] }, async (request, reply) => {
    const principal = authenticatedPrincipal(request);
    const denied = await requirePlatformPermission(principal, CommunicationPermissions.ConstraintsManage, container);
    if (denied) return reply.code(denied.status).send(denied.body);
    const params = TenantParams.parse(request.params);
    const missing = await requireCustomerTenant(params.tenantId, container);
    if (missing) return reply.code(missing.status).send(missing.body);
    const patch = stripUndefined(ConstraintsPatchBody.parse(request.body));
    const result = await updateTenantConstraints(
      { tenantId: params.tenantId, actorUserId: principal.userId, correlationId: request.id, patch },
      { ...container, emitter: container.emitter },
    );
    if (!result.isSuccess) return reply.code(400).send(errorBody(result.error));
    const { changes, ...view } = result.value;
    if (changes.length > 0) {
      await container.operatorAudit.record(operatorOf(request, principal), {
        action: 'communication.tenant_constraints_updated',
        resourceType: 'CommunicationTenantConstraints',
        resourceId: params.tenantId,
        targetTenantId: params.tenantId,
        ...changeSnapshots(changes),
      });
    }
    return reply.send(view);
  });

  app.get('/communication/admin/audit', { preHandler: [app.authenticate] }, async (request, reply) => {
    const denied = await requirePlatformPermission(authenticatedPrincipal(request), CommunicationPermissions.PlatformManage, container);
    if (denied) return reply.code(denied.status).send(denied.body);
    const query = AuditQuery.parse(request.query);
    return reply.send(
      await listConfigurationAudit(
        {
          ...(query.tenantId !== undefined ? { tenantId: query.tenantId } : {}),
          ...(query.scope !== undefined ? { scope: query.scope } : {}),
          skip: query.skip,
          take: query.take,
        },
        container,
      ),
    );
  });
}
