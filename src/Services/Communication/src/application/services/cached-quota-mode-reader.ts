import { QUOTA_POLICY_DEFAULT_MODE } from '../../domain/usage/communication-quota-policy.js';
import type { QuotaEnforcementMode } from '../../domain/usage/quota-enforcement-mode.js';
import type { CommunicationQuotaPolicyRepository } from '../ports/communication-quota-policy-repository.js';

/** Fuente del modo vigente de las cuotas: la consultan las cuotas en cada operación. */
export interface QuotaModeSource {
  current(): Promise<QuotaEnforcementMode>;
}

const LIFETIME_MS = 30_000;

/**
 * Modo vigente con caché local de 30 s: cada operación no relee la base. Sin fila, el valor aprobado (Measure).
 * Un cambio en esta instancia la invalida; otra réplica lo toma al vencer.
 */
export class CachedQuotaModeReader implements QuotaModeSource {
  private cached: { mode: QuotaEnforcementMode; expiresAt: number } | null = null;

  constructor(
    private readonly policies: Pick<CommunicationQuotaPolicyRepository, 'get'>,
    private readonly clock: () => number = Date.now,
  ) {}

  async current(): Promise<QuotaEnforcementMode> {
    const now = this.clock();
    if (this.cached && this.cached.expiresAt > now) return this.cached.mode;
    const mode = (await this.policies.get())?.mode ?? QUOTA_POLICY_DEFAULT_MODE;
    this.cached = { mode, expiresAt: now + LIFETIME_MS };
    return mode;
  }

  invalidate(): void {
    this.cached = null;
  }
}
