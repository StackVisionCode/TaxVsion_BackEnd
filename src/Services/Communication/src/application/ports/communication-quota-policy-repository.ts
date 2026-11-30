import type { Result } from '../../domain/shared/result.js';
import type {
  CommunicationQuotaPolicy,
  CommunicationQuotaPolicyChange,
} from '../../domain/usage/communication-quota-policy.js';

/** La única fila del interruptor de cuotas y su historial. */
export interface CommunicationQuotaPolicyRepository {
  /** La política guardada; null si nunca se cambió (rige el valor aprobado). */
  get(): Promise<CommunicationQuotaPolicy | null>;
  /** Guarda la fila y sus cambios pendientes; falla con conflicto si otra versión se guardó antes. */
  save(policy: CommunicationQuotaPolicy): Promise<Result<void>>;
  /** Últimos cambios, lo más nuevo primero. */
  listChanges(take: number): Promise<CommunicationQuotaPolicyChange[]>;
}
