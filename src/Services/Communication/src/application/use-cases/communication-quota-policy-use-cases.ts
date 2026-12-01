import { Result } from '../../domain/shared/result.js';
import {
  CommunicationQuotaPolicy,
  type CommunicationQuotaPolicyChange,
  type QuotaKeyModes,
} from '../../domain/usage/communication-quota-policy.js';
import type { QuotaEnforcementMode } from '../../domain/usage/quota-enforcement-mode.js';
import { logger } from '../../infrastructure/logger/logger.js';
import type { CommunicationQuotaPolicyRepository } from '../ports/communication-quota-policy-repository.js';
import type { CachedQuotaModeReader } from '../services/cached-quota-mode-reader.js';
import type { QuotaModeAnnouncer } from '../services/quota-mode-announcer.js';

export interface QuotaPolicyDeps {
  readonly quotaPolicies: CommunicationQuotaPolicyRepository;
  readonly quotaMode: Pick<CachedQuotaModeReader, 'invalidate'>;
  /** Inv. 08 F3: avisa a Subscription del modo nuevo (opcional en pruebas). */
  readonly quotaModeAnnouncer?: Pick<QuotaModeAnnouncer, 'announceChange'> | undefined;
}

/** `GET /communication/admin/quota-policy`. Sin cambios guardados, las fechas van vacías. */
export interface QuotaPolicyResponse {
  readonly mode: QuotaEnforcementMode;
  /** Modo propio de grabación y transcripción. */
  readonly keyModes: QuotaKeyModes;
  readonly updatedAtUtc: string | null;
  readonly updatedBy: string | null;
}

export interface QuotaPolicyChangeItem {
  readonly setting: string;
  readonly before: string;
  readonly after: string;
  readonly reason: string;
  readonly changedBy: string;
  readonly atUtc: string;
}

export async function getQuotaPolicy(deps: Pick<QuotaPolicyDeps, 'quotaPolicies'>): Promise<QuotaPolicyResponse> {
  const stored = await deps.quotaPolicies.get();
  return toResponse(stored ?? CommunicationQuotaPolicy.createDefault(), stored !== null);
}

const MAX_HISTORY = 200;

export async function listQuotaPolicyChanges(
  take: number,
  deps: Pick<QuotaPolicyDeps, 'quotaPolicies'>,
): Promise<QuotaPolicyChangeItem[]> {
  const changes = await deps.quotaPolicies.listChanges(Math.min(Math.max(take, 1), MAX_HISTORY));
  return changes.map(toItem);
}

/**
 * PlatformAdmin cambia el modo con un motivo; cada modo pasa por su método con nombre y deja historial. Con `key`
 * cambia solo el de grabación o el de transcripción.
 */
export async function changeQuotaPolicyMode(
  command: { mode: QuotaEnforcementMode; reason: string | null | undefined; actorUserId: string; key?: string | null | undefined },
  deps: QuotaPolicyDeps,
): Promise<Result<QuotaPolicyResponse>> {
  const allowed = CommunicationQuotaPolicy.validateChange(command.reason, command.actorUserId);
  if (!allowed.isSuccess) return Result.fail(allowed.error);

  const policy = (await deps.quotaPolicies.get()) ?? CommunicationQuotaPolicy.createDefault();
  const before = policy.mode;
  const changed = command.key
    ? policy.changeKeyMode(command.key, command.mode, command.reason ?? '', command.actorUserId)
    : applyMode(policy, command.mode, command.reason ?? '', command.actorUserId);
  if (!changed.isSuccess) return Result.fail(changed.error);

  const saved = await deps.quotaPolicies.save(policy);
  if (!saved.isSuccess) return Result.fail(saved.error);
  deps.quotaMode.invalidate();
  logger.info({ key: command.key ?? null, before, after: policy.mode, actorUserId: command.actorUserId }, 'communication quota policy changed');
  // Guardado el cambio: si el aviso falla, el próximo arranque vuelve a anunciar el modo vigente.
  await deps.quotaModeAnnouncer
    ?.announceChange(policy)
    .catch((err: unknown) => logger.warn({ err }, 'quota mode announcement failed'));
  return Result.ok(toResponse(policy, true));
}

function applyMode(policy: CommunicationQuotaPolicy, mode: QuotaEnforcementMode, reason: string, actor: string): Result<void> {
  switch (mode) {
    case 'Enforce':
      return policy.startEnforcing(reason, actor);
    case 'Measure':
      return policy.backToMeasuring(reason, actor);
    case 'Off':
      return policy.turnOff(reason, actor);
  }
}

function toResponse(policy: CommunicationQuotaPolicy, stored: boolean): QuotaPolicyResponse {
  const s = policy.toSnapshot();
  return {
    mode: s.mode,
    keyModes: s.keyModes,
    updatedAtUtc: stored ? s.updatedAtUtc.toISOString() : null,
    updatedBy: stored ? s.updatedByUserId : null,
  };
}

function toItem(c: CommunicationQuotaPolicyChange): QuotaPolicyChangeItem {
  return {
    setting: c.setting,
    before: c.before,
    after: c.after,
    reason: c.reason,
    changedBy: c.changedByUserId,
    atUtc: c.atUtc.toISOString(),
  };
}
