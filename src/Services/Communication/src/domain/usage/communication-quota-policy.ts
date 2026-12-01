import { makeError, Result, type DomainError } from '../shared/result.js';
import { CommunicationQuotaKeys, type CommunicationQuotaKey } from './communication-quota.js';
import type { QuotaEnforcementMode, QuotaReservationMode } from './quota-enforcement-mode.js';

/** Id de la única fila (toda la plataforma, sin oficina). */
export const COMMUNICATION_QUOTA_POLICY_ID = 'global';
export const QUOTA_POLICY_MAX_REASON_LENGTH = 500;
export const QUOTA_POLICY_DEFAULT_MODE: QuotaEnforcementMode = 'Measure';
/** Decisión del dueño (2026-12-01): grabación y transcripción se hacen cumplir por defecto. */
export const QUOTA_KEY_DEFAULT_MODE: QuotaReservationMode = 'Enforce';
export const QUOTA_KEY_MODES_SINCE = new Date(Date.UTC(2026, 11, 1));

/** Cuotas con modo propio; las demás del libro siguen el interruptor general. */
export const KEY_MODE_QUOTAS = [CommunicationQuotaKeys.RecordingMinutes, CommunicationQuotaKeys.TranscriptMinutes] as const;
export type KeyModeQuota = (typeof KEY_MODE_QUOTAS)[number];
export type QuotaKeyModes = Readonly<Record<KeyModeQuota, QuotaReservationMode>>;

export function isKeyModeQuota(key: string): key is KeyModeQuota {
  return (KEY_MODE_QUOTAS as readonly string[]).includes(key);
}

export interface CommunicationQuotaPolicySnapshot {
  readonly id: string;
  readonly mode: QuotaEnforcementMode;
  /** Modo de grabación y transcripción; `Off` del interruptor general los apaga igual. */
  readonly keyModes: QuotaKeyModes;
  /** Versión guardada (0 = nunca se guardó); el repositorio la usa para la concurrencia optimista. */
  readonly version: number;
  readonly updatedAtUtc: Date;
  readonly updatedByUserId: string | null;
}

/** Un cambio de la política (auditoría): qué valor, antes y después, por qué, quién y cuándo. */
export interface CommunicationQuotaPolicyChange {
  readonly setting: string;
  readonly before: string;
  readonly after: string;
  readonly reason: string;
  readonly changedByUserId: string;
  readonly atUtc: Date;
}

export const CommunicationQuotaPolicyErrorCodes = {
  ReasonRequired: 'QuotaPolicy.ReasonRequired',
  ReasonTooLong: 'QuotaPolicy.ReasonTooLong',
  ActorRequired: 'QuotaPolicy.ActorRequired',
  NoChange: 'QuotaPolicy.NoChange',
  ConcurrencyConflict: 'QuotaPolicy.ConcurrencyConflict',
  KeyModeNotAllowed: 'QuotaPolicy.KeyModeNotAllowed',
} as const;

export const CommunicationQuotaPolicyErrors = {
  reasonRequired(): DomainError {
    return makeError(CommunicationQuotaPolicyErrorCodes.ReasonRequired, 'A reason is required to change the policy.');
  },
  reasonTooLong(): DomainError {
    return makeError(CommunicationQuotaPolicyErrorCodes.ReasonTooLong, 'The reason exceeds the maximum length.', {
      maxLength: QUOTA_POLICY_MAX_REASON_LENGTH,
    });
  },
  actorRequired(): DomainError {
    return makeError(CommunicationQuotaPolicyErrorCodes.ActorRequired, 'The platform admin who changes the policy is required.');
  },
  noChange(): DomainError {
    return makeError(CommunicationQuotaPolicyErrorCodes.NoChange, 'The policy already has these values.');
  },
  keyModeNotAllowed(): DomainError {
    return makeError(
      CommunicationQuotaPolicyErrorCodes.KeyModeNotAllowed,
      'Only recording and transcription minutes have their own mode, and only Measure or Enforce.',
    );
  },
  concurrencyConflict(): DomainError {
    return makeError(
      CommunicationQuotaPolicyErrorCodes.ConcurrencyConflict,
      'Someone else changed the policy at the same time. Reload and try again.',
    );
  },
};

/**
 * Interruptor de las cuotas del libro de Communication (COM-009) para toda la plataforma: una fila sin oficina.
 * Es de Communication porque Communication aplica sus cuotas. Lo cambia PlatformAdmin sin redesplegar: un método
 * con nombre por modo, siempre con motivo y actor, que deja su cambio pendiente para el historial.
 */
export class CommunicationQuotaPolicy {
  private readonly changes: CommunicationQuotaPolicyChange[] = [];

  private constructor(private state: CommunicationQuotaPolicySnapshot) {}

  /** Valor aprobado: reuniones midiendo (2026-11-30); grabación y transcripción en Enforce (2026-12-01). */
  static createDefault(now: Date = new Date()): CommunicationQuotaPolicy {
    return new CommunicationQuotaPolicy({
      id: COMMUNICATION_QUOTA_POLICY_ID,
      mode: QUOTA_POLICY_DEFAULT_MODE,
      keyModes: defaultKeyModes(),
      version: 0,
      updatedAtUtc: now,
      updatedByUserId: null,
    });
  }

  static rehydrate(snapshot: CommunicationQuotaPolicySnapshot): CommunicationQuotaPolicy {
    return new CommunicationQuotaPolicy({ ...snapshot });
  }

  /** Motivo y actor obligatorios en todo cambio; se puede comprobar antes de cargar la política. */
  static validateChange(reason: string | null | undefined, actorUserId: string): Result<void> {
    const trimmed = reason?.trim() ?? '';
    if (trimmed.length === 0) return Result.fail(CommunicationQuotaPolicyErrors.reasonRequired());
    if (trimmed.length > QUOTA_POLICY_MAX_REASON_LENGTH) return Result.fail(CommunicationQuotaPolicyErrors.reasonTooLong());
    if (!actorUserId) return Result.fail(CommunicationQuotaPolicyErrors.actorRequired());
    return Result.okVoid();
  }

  startEnforcing(reason: string, actorUserId: string, now: Date = new Date()): Result<void> {
    return this.changeMode('Enforce', reason, actorUserId, now);
  }

  backToMeasuring(reason: string, actorUserId: string, now: Date = new Date()): Result<void> {
    return this.changeMode('Measure', reason, actorUserId, now);
  }

  /** Rollback: las llamadas vuelven al conteo anterior y no se llama al libro. */
  turnOff(reason: string, actorUserId: string, now: Date = new Date()): Result<void> {
    return this.changeMode('Off', reason, actorUserId, now);
  }

  /** Cambia el modo de grabación o de transcripción (solo Measure o Enforce), con motivo e historial. */
  changeKeyMode(key: string, mode: QuotaEnforcementMode, reason: string, actorUserId: string, now: Date = new Date()): Result<void> {
    if (!isKeyModeQuota(key) || mode === 'Off') return Result.fail(CommunicationQuotaPolicyErrors.keyModeNotAllowed());
    const valid = CommunicationQuotaPolicy.validateChange(reason, actorUserId);
    if (!valid.isSuccess) return valid;
    const before = this.state.keyModes[key];
    if (before === mode) return Result.fail(CommunicationQuotaPolicyErrors.noChange());

    this.state = { ...this.state, keyModes: { ...this.state.keyModes, [key]: mode }, updatedAtUtc: now, updatedByUserId: actorUserId };
    this.changes.push({ setting: key, before, after: mode, reason: reason.trim(), changedByUserId: actorUserId, atUtc: now });
    return Result.okVoid();
  }

  get mode(): QuotaEnforcementMode {
    return this.state.mode;
  }

  /** Modo vigente de una cuota del libro: `Off` general manda; grabación y transcripción tienen el suyo. */
  modeFor(key: CommunicationQuotaKey): QuotaEnforcementMode {
    if (this.state.mode === 'Off' || !isKeyModeQuota(key)) return this.state.mode;
    return this.state.keyModes[key];
  }

  get version(): number {
    return this.state.version;
  }

  /** Cambios aún sin guardar, en orden. */
  pendingChanges(): readonly CommunicationQuotaPolicyChange[] {
    return [...this.changes];
  }

  toSnapshot(): CommunicationQuotaPolicySnapshot {
    return this.state;
  }

  // Un solo camino para todo cambio: valida, aplica y deja el cambio para el historial.
  private changeMode(mode: QuotaEnforcementMode, reason: string, actorUserId: string, now: Date): Result<void> {
    const valid = CommunicationQuotaPolicy.validateChange(reason, actorUserId);
    if (!valid.isSuccess) return valid;
    if (this.state.mode === mode) return Result.fail(CommunicationQuotaPolicyErrors.noChange());

    const before = this.state.mode;
    this.state = { ...this.state, mode, updatedAtUtc: now, updatedByUserId: actorUserId };
    this.changes.push({ setting: 'Mode', before, after: mode, reason: reason.trim(), changedByUserId: actorUserId, atUtc: now });
    return Result.okVoid();
  }
}

export function defaultKeyModes(): QuotaKeyModes {
  return {
    [CommunicationQuotaKeys.RecordingMinutes]: QUOTA_KEY_DEFAULT_MODE,
    [CommunicationQuotaKeys.TranscriptMinutes]: QUOTA_KEY_DEFAULT_MODE,
  };
}
