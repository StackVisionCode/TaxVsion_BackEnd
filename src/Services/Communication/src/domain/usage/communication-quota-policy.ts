import { makeError, Result, type DomainError } from '../shared/result.js';
import type { QuotaEnforcementMode } from './quota-enforcement-mode.js';

/** Id de la única fila (toda la plataforma, sin oficina). */
export const COMMUNICATION_QUOTA_POLICY_ID = 'global';
export const QUOTA_POLICY_MAX_REASON_LENGTH = 500;
export const QUOTA_POLICY_DEFAULT_MODE: QuotaEnforcementMode = 'Measure';

export interface CommunicationQuotaPolicySnapshot {
  readonly id: string;
  readonly mode: QuotaEnforcementMode;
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

  /** Valor aprobado (2026-11-30): midiendo. */
  static createDefault(now: Date = new Date()): CommunicationQuotaPolicy {
    return new CommunicationQuotaPolicy({
      id: COMMUNICATION_QUOTA_POLICY_ID,
      mode: QUOTA_POLICY_DEFAULT_MODE,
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

  get mode(): QuotaEnforcementMode {
    return this.state.mode;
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
