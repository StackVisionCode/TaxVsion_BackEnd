import type { CommunicationQuotaPolicyRepository } from '../../src/application/ports/communication-quota-policy-repository.js';
import {
  CommunicationQuotaPolicy,
  CommunicationQuotaPolicyErrors,
  type CommunicationQuotaPolicyChange,
  type CommunicationQuotaPolicySnapshot,
} from '../../src/domain/usage/communication-quota-policy.js';
import { Result } from '../../src/domain/shared/result.js';

/** Fila única de la política en memoria, con la misma concurrencia optimista que Prisma. */
export class InMemoryQuotaPolicyRepository implements CommunicationQuotaPolicyRepository {
  row: CommunicationQuotaPolicySnapshot | null = null;
  readonly changes: CommunicationQuotaPolicyChange[] = [];
  reads = 0;

  async get(): Promise<CommunicationQuotaPolicy | null> {
    this.reads += 1;
    return this.row ? CommunicationQuotaPolicy.rehydrate(this.row) : null;
  }

  async save(policy: CommunicationQuotaPolicy): Promise<Result<void>> {
    const snapshot = policy.toSnapshot();
    if ((this.row?.version ?? 0) !== snapshot.version) return Result.fail(CommunicationQuotaPolicyErrors.concurrencyConflict());
    this.row = { ...snapshot, version: snapshot.version + 1 };
    this.changes.push(...policy.pendingChanges());
    return Result.okVoid();
  }

  async listChanges(take: number): Promise<CommunicationQuotaPolicyChange[]> {
    return [...this.changes].reverse().slice(0, take);
  }
}
