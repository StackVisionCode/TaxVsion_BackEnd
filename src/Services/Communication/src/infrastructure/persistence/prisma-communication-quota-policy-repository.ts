import { randomUUID } from 'node:crypto';
import { Prisma, type PrismaClient } from '@prisma/client';
import type { CommunicationQuotaPolicyRepository } from '../../application/ports/communication-quota-policy-repository.js';
import { Result } from '../../domain/shared/result.js';
import {
  COMMUNICATION_QUOTA_POLICY_ID,
  CommunicationQuotaPolicy,
  CommunicationQuotaPolicyErrors,
  QUOTA_KEY_DEFAULT_MODE,
  QUOTA_POLICY_DEFAULT_MODE,
  type CommunicationQuotaPolicyChange,
} from '../../domain/usage/communication-quota-policy.js';
import { CommunicationQuotaKeys } from '../../domain/usage/communication-quota.js';
import {
  QuotaEnforcementModes,
  type QuotaEnforcementMode,
  type QuotaReservationMode,
} from '../../domain/usage/quota-enforcement-mode.js';
import { logger } from '../logger/logger.js';

/** Clave duplicada en SQL Server vía Prisma: otra réplica creó la fila primero. */
const UNIQUE_VIOLATION = 'P2002';

export class PrismaCommunicationQuotaPolicyRepository implements CommunicationQuotaPolicyRepository {
  constructor(private readonly prisma: PrismaClient) {}

  async get(): Promise<CommunicationQuotaPolicy | null> {
    const row = await this.prisma.communicationQuotaPolicy.findUnique({ where: { Id: COMMUNICATION_QUOTA_POLICY_ID } });
    if (!row) return null;
    return CommunicationQuotaPolicy.rehydrate({
      id: row.Id,
      mode: toMode(row.Mode),
      keyModes: {
        [CommunicationQuotaKeys.RecordingMinutes]: toKeyMode(row.RecordingMode),
        [CommunicationQuotaKeys.TranscriptMinutes]: toKeyMode(row.TranscriptMode),
      },
      version: row.Version,
      updatedAtUtc: row.UpdatedAtUtc,
      updatedByUserId: row.UpdatedByUserId?.toLowerCase() ?? null,
    });
  }

  async save(policy: CommunicationQuotaPolicy): Promise<Result<void>> {
    const s = policy.toSnapshot();
    const changes = policy.pendingChanges();
    try {
      const saved = await this.prisma.$transaction(async (tx) => {
        const data = {
          Mode: s.mode,
          RecordingMode: s.keyModes[CommunicationQuotaKeys.RecordingMinutes],
          TranscriptMode: s.keyModes[CommunicationQuotaKeys.TranscriptMinutes],
          Version: s.version + 1, UpdatedAtUtc: s.updatedAtUtc, UpdatedByUserId: s.updatedByUserId };
        if (s.version === 0) {
          await tx.communicationQuotaPolicy.create({ data: { Id: s.id, ...data } });
        } else {
          const updated = await tx.communicationQuotaPolicy.updateMany({ where: { Id: s.id, Version: s.version }, data });
          if (updated.count === 0) return false;
        }
        await tx.communicationQuotaPolicyChange.createMany({ data: changes.map((c) => toChangeRow(s.id, c)) });
        return true;
      });
      return saved ? Result.okVoid() : Result.fail(CommunicationQuotaPolicyErrors.concurrencyConflict());
    } catch (err) {
      if (err instanceof Prisma.PrismaClientKnownRequestError && err.code === UNIQUE_VIOLATION)
        return Result.fail(CommunicationQuotaPolicyErrors.concurrencyConflict());
      throw err;
    }
  }

  async listChanges(take: number): Promise<CommunicationQuotaPolicyChange[]> {
    const rows = await this.prisma.communicationQuotaPolicyChange.findMany({ orderBy: { AtUtc: 'desc' }, take });
    return rows.map((r) => ({
      setting: r.Setting,
      before: r.Before,
      after: r.After,
      reason: r.Reason,
      changedByUserId: r.ChangedByUserId.toLowerCase(),
      atUtc: r.AtUtc,
    }));
  }
}

function toChangeRow(policyId: string, c: CommunicationQuotaPolicyChange) {
  return {
    Id: randomUUID(),
    PolicyId: policyId,
    Setting: c.setting,
    Before: c.before,
    After: c.after,
    Reason: c.reason,
    ChangedByUserId: c.changedByUserId,
    AtUtc: c.atUtc,
  };
}

// Un valor desconocido en la base no apaga ni endurece nada: se lee el valor aprobado y se deja rastro.
function toMode(value: string): QuotaEnforcementMode {
  if ((QuotaEnforcementModes as readonly string[]).includes(value)) return value as QuotaEnforcementMode;
  logger.warn({ value }, 'CommunicationQuotaPolicy: unknown mode in the database; using the default');
  return QUOTA_POLICY_DEFAULT_MODE;
}

function toKeyMode(value: string): QuotaReservationMode {
  if (value === 'Measure' || value === 'Enforce') return value;
  logger.warn({ value }, 'CommunicationQuotaPolicy: unknown key mode in the database; using the default');
  return QUOTA_KEY_DEFAULT_MODE;
}
