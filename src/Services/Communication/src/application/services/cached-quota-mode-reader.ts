import { CommunicationQuotaPolicy } from '../../domain/usage/communication-quota-policy.js';
import type { CommunicationQuotaKey } from '../../domain/usage/communication-quota.js';
import type { QuotaEnforcementMode } from '../../domain/usage/quota-enforcement-mode.js';
import type { CommunicationQuotaPolicyRepository } from '../ports/communication-quota-policy-repository.js';

/** Fuente del modo vigente de las cuotas: la consultan las cuotas en cada operación. */
export interface QuotaModeSource {
  /** Interruptor general (`Off` apaga el libro). */
  current(): Promise<QuotaEnforcementMode>;
  /** Modo de una cuota del libro (grabación y transcripción tienen el suyo). */
  currentFor(key: CommunicationQuotaKey): Promise<QuotaEnforcementMode>;
}

const LIFETIME_MS = 30_000;

/**
 * Modo vigente con caché local de 30 s: cada operación no relee la base. Sin fila, el valor aprobado (reuniones en
 * Measure; grabación y transcripción en Enforce). Un cambio en esta instancia la invalida; otra réplica lo toma al vencer.
 */
export class CachedQuotaModeReader implements QuotaModeSource {
  private cached: { policy: CommunicationQuotaPolicy; expiresAt: number } | null = null;

  constructor(
    private readonly policies: Pick<CommunicationQuotaPolicyRepository, 'get'>,
    private readonly clock: () => number = Date.now,
  ) {}

  async current(): Promise<QuotaEnforcementMode> {
    return (await this.policy()).mode;
  }

  async currentFor(key: CommunicationQuotaKey): Promise<QuotaEnforcementMode> {
    return (await this.policy()).modeFor(key);
  }

  invalidate(): void {
    this.cached = null;
  }

  private async policy(): Promise<CommunicationQuotaPolicy> {
    const now = this.clock();
    if (this.cached && this.cached.expiresAt > now) return this.cached.policy;
    const policy = (await this.policies.get()) ?? CommunicationQuotaPolicy.createDefault(new Date(0));
    this.cached = { policy, expiresAt: now + LIFETIME_MS };
    return policy;
  }
}
