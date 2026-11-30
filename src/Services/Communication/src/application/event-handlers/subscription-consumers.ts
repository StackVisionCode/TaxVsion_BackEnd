import type { TenantCommunicationLimitsSnapshot } from '../../domain/settings/tenant-communication-limits.js';
import type { IncomingEnvelope } from '../ports/event-consumer.js';
import type { LimitsRepository } from '../ports/settings-repository.js';
import { applyLimitsUpdate } from '../use-cases/settings-use-cases.js';
import type { RealtimeEmitter } from '../ports/realtime-emitter.js';
import {
  NotificationSocketEvents,
  type AccessChangedDto,
} from '../../contracts/socket/notification-socket-events.js';
import { CatalogSocketEvents, type CatalogChangedDto } from '../../contracts/socket/catalog-socket-events.js';

/**
 * Consumer Subscription -> proyeccion `TenantCommunicationLimits`.
 *
 * Escucha el evento unico `subscription.entitlements_changed.v1` (reemplaza a los
 * cuatro antiguos activated/plan_changed/seats_purchased/suspended, retirados en la
 * fase de cleanup del rediseno de Subscription). El payload trae `entitlementValues`,
 * el snapshot resuelto completo (key -> valor stringificado) en el mismo instante del
 * recalculo — no hace falta un round-trip a Subscription para leerlo.
 *
 * Ningun plan define todavia claves `communication.*` (el catalogo actual solo siembra
 * `module.*` y limites core como `seats.max`/`storage.max_bytes`), asi que estas
 * lecturas caen a los defaults conservadores de siempre hasta que ese catalogo se
 * extienda — mismo comportamiento que el consumer anterior.
 */
export function bindSubscriptionConsumers(
  register: (eventType: string, handler: (env: IncomingEnvelope) => Promise<void>) => void,
  deps: {
    limits: LimitsRepository;
    planCodeCache?: { invalidate(tenantId: string): void };
    modulesCache?: { invalidate(tenantId: string): void };
    /** Los valores efectivos de la oficina dependen del plan: se recomputan tras cada cambio. */
    effectiveSettings?: { invalidateTenant(tenantId: string): Promise<void> };
    /** Opcional: sin emisor la proyeccion se actualiza igual, solo no se avisa en vivo. */
    emitter?: RealtimeEmitter;
  },
): void {
  // CAT-F5.2 — Admin editó el catálogo (crear/publicar/precios/archivar plan o add-on). Broadcast
  // platform-wide: todos los frontends (landing + CRM + portal) refetchean el listado publico sin
  // accion manual. El evento NO lleva snapshot — es un "trigger refetch" conscious del flujo real-time
  // existente (el detalle lo tiene el GET publico).
  register('subscription.catalog_changed.v1', async (env) => {
    if (!deps.emitter) return;
    const payload: CatalogChangedDto = {
      changeKind: getString(env.payload, 'changeKind', 'ChangeKind') ?? 'unknown',
      entityId: getString(env.payload, 'entityId', 'EntityId') ?? null,
      entityCode: getString(env.payload, 'entityCode', 'EntityCode') ?? null,
    };
    deps.emitter.emitBroadcast({
      event: CatalogSocketEvents.Changed,
      envelope: {
        eventId: crypto.randomUUID(),
        correlationId: '',
        emittedAtUtc: new Date().toISOString(),
        payload,
      },
    });
  });

  register('subscription.module_category_changed.v1', async (env) => {
    if (!deps.emitter) return;
    const payload: CatalogChangedDto = {
      changeKind: 'module.configuration',
      entityId: null,
      entityCode: getString(env.payload, 'moduleCode', 'ModuleCode') ?? null,
    };
    deps.emitter.emitBroadcast({
      event: CatalogSocketEvents.Changed,
      envelope: {
        eventId: crypto.randomUUID(),
        correlationId: env.correlationId ?? '',
        emittedAtUtc: new Date().toISOString(),
        payload,
      },
    });
  });

  register('subscription.entitlements_changed.v1', async (env) => {
    const snapshot = extractLimitsSnapshot(env);
    if (!snapshot) return;
    await applyLimitsUpdate(snapshot, deps);

    // A5 — cambiaron los modulos que el plan habilita, asi que el sidebar del CRM y las areas del
    // portal quedaron viejos. Va al room de MIEMBROS, no al del tenant: un invitado de meeting no
    // tiene acceso que refrescar. El payload no lleva nada del plan (ni codigo ni precio): solo dice
    // "volve a pedir el bootstrap", que es lo unico que el portal puede mostrar sin semantica
    // comercial.
    if (!deps.emitter) return;
    const payload: AccessChangedDto = { scope: 'tenant', permissionsVersion: null };
    deps.emitter.emitToTenantMembers({
      tenantId: env.tenantId,
      event: NotificationSocketEvents.AccessChanged,
      envelope: {
        eventId: crypto.randomUUID(),
        correlationId: '',
        emittedAtUtc: new Date().toISOString(),
        payload,
      },
    });
  });
}

function extractLimitsSnapshot(env: IncomingEnvelope): TenantCommunicationLimitsSnapshot | null {
  const planCode = getString(env.payload, 'planCode', 'PlanCode');
  if (!planCode) return null;

  const entitlementValues = getEntitlementValues(env.payload);
  const subscriptionStatus = getString(env.payload, 'subscriptionStatus', 'SubscriptionStatus');
  const grantsAccess = getBoolean(env.payload, 'grantsAccess', 'GrantsAccess');

  // Clave ausente → null: rige el valor global (PlatformCommunicationSettings), no un default de código.
  const num = (key: string): number | null => getEntitlementNumber(entitlementValues, key) ?? null;
  const bool = (key: string): boolean | null => getEntitlementBool(entitlementValues, key) ?? null;
  return {
    tenantId: env.tenantId,
    planCode,
    maxMeetingParticipants: num('communication.max_participants_per_meeting'),
    maxMeetingMinutes: num('communication.max_meeting_minutes'),
    maxConcurrentCalls: num('communication.max_concurrent_calls'),
    maxMonthlyMinutes: num('communication.max_monthly_minutes'),
    recordingEnabled: bool('communication.recording_enabled'),
    supportEnabled: bool('communication.support_chat_enabled') ?? true,
    // PB-11: la regla de acceso es de Subscription; un evento viejo sin `grantsAccess` sigue con el estado.
    isSuspended: grantsAccess === null ? subscriptionStatus === 'Suspended' : !grantsAccess,
    enabledModules: extractEnabledModules(entitlementValues),
    maxRecordingMinutesMeeting: num('communication.max_recording_minutes.meeting'),
    maxRecordingMinutesAudioCall: num('communication.max_recording_minutes.audio_call'),
    maxRecordingMinutesVideoCall: num('communication.max_recording_minutes.video_call'),
    recordingVideoEnabled: bool('communication.recording_video_enabled'),
    transcriptEnabled: bool('communication.transcript_enabled'),
    callsEnabled: bool('communication.calls_enabled'),
    maxCallMinutes: num('communication.max_call_minutes'),
    // COM-009: `unlimited` no es número → null = sin tope, igual que la clave ausente.
    recordingMinutesPerPeriod: num('communication.recording_minutes_per_period'),
    transcriptMinutesPerPeriod: num('communication.transcript_minutes_per_period'),
    maxConcurrentMeetings: num('communication.max_concurrent_meetings'),
    usagePeriodAnchorUtc: getUtcDate(env.payload, 'currentPeriodStartUtc', 'CurrentPeriodStartUtc'),
    revisionNumber: getNumber(env.payload, 'revisionNumber', 'RevisionNumber'),
    overriddenKeys: getStringList(env.payload, 'overriddenKeys', 'OverriddenKeys'),
    updatedAtUtc: new Date(),
  };
}

/** Lista de textos del evento; un evento viejo sin la propiedad se lee como lista vacía. */
function getStringList(src: Record<string, unknown>, ...keys: string[]): string[] {
  for (const key of keys) {
    const value = src[key];
    if (Array.isArray(value)) return value.filter((item): item is string => typeof item === 'string');
  }
  return [];
}

/** Booleano del evento; ausente o null = sin dato (evento viejo). */
function getBoolean(src: Record<string, unknown>, ...keys: string[]): boolean | null {
  for (const key of keys) {
    const value = src[key];
    if (typeof value === 'boolean') return value;
  }
  return null;
}

function getNumber(src: Record<string, unknown>, ...keys: string[]): number | null {
  for (const key of keys) {
    const value = src[key];
    if (typeof value === 'number' && Number.isFinite(value)) return value;
    if (typeof value === 'string' && value.trim() !== '' && Number.isFinite(Number(value))) return Number(value);
  }
  return null;
}

/**
 * Modulos habilitados (`module.*` con valor `true`, sin el prefijo) — espejo de
 * `BuildingBlocks.Messaging...TenantEntitlementModuleExtensions.ExtractEnabledModules` (.NET).
 */
function extractEnabledModules(entitlementValues: Record<string, string>): string[] {
  const modules: string[] = [];
  for (const [key, value] of Object.entries(entitlementValues)) {
    if (key.startsWith('module.') && (value === 'True' || value === 'true')) {
      modules.push(key.slice('module.'.length));
    }
  }
  return modules;
}

function getEntitlementValues(payload: Record<string, unknown>): Record<string, string> {
  const raw = payload['entitlementValues'] ?? payload['EntitlementValues'];
  return raw && typeof raw === 'object' ? (raw as Record<string, string>) : {};
}

function getEntitlementNumber(entitlementValues: Record<string, string>, key: string): number | undefined {
  const raw = entitlementValues[key];
  if (raw === undefined) return undefined;
  const parsed = Number.parseInt(raw, 10);
  return Number.isFinite(parsed) ? parsed : undefined;
}

function getEntitlementBool(entitlementValues: Record<string, string>, key: string): boolean | undefined {
  const raw = entitlementValues[key];
  if (raw === 'True' || raw === 'true') return true;
  if (raw === 'False' || raw === 'false') return false;
  return undefined;
}

// .NET puede serializar un DateTime sin zona: se lee como UTC.
function getUtcDate(src: Record<string, unknown>, ...keys: string[]): Date | null {
  const raw = getString(src, ...keys);
  if (!raw) return null;
  const date = new Date(/[zZ]|[+-]\d{2}:\d{2}$/.test(raw) ? raw : `${raw}Z`);
  return Number.isNaN(date.getTime()) ? null : date;
}

function getString(src: Record<string, unknown>, ...keys: string[]): string | undefined {
  for (const k of keys) {
    const v = src[k];
    if (typeof v === 'string') return v;
  }
  return undefined;
}
