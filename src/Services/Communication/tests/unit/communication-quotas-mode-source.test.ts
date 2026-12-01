import { describe, expect, it } from 'vitest';
import { randomUUID } from 'node:crypto';
import { CommunicationQuotaKeys } from '../../src/domain/usage/communication-quota.js';
import type { QuotaEnforcementMode } from '../../src/domain/usage/quota-enforcement-mode.js';
import { buildQuotas } from '../helpers/fake-communication-quotas.js';

/** La cuota lee el interruptor de la política en cada operación (no la configuración del proceso). */
describe('CommunicationQuotas mode source', () => {
  it('follows the policy without rebuilding the service', async () => {
    let mode: QuotaEnforcementMode = 'Off';
    const { quotas, ledger } = buildQuotas({
      modeSource: { current: async () => mode, currentFor: async () => mode },
      limits: { recordingMinutesPerPeriod: 100 },
    });
    const tenantId = randomUUID();

    expect(await quotas.isEnabled()).toBe(false);
    await quotas.reserveRecording({ tenantId, sessionId: randomUUID(), capMinutes: 10 });
    const period = (await quotas.currentPeriod(tenantId)).key;
    expect((await ledger.getUsage(tenantId, CommunicationQuotaKeys.RecordingMinutes, period)).reserved).toBe(0);

    mode = 'Measure';
    expect(await quotas.isEnabled()).toBe(true);
    await quotas.reserveRecording({ tenantId, sessionId: randomUUID(), capMinutes: 10 });
    expect((await ledger.getUsage(tenantId, CommunicationQuotaKeys.RecordingMinutes, period)).reserved).toBe(10);
  });

  it('Enforce from the policy denies past the limit; Measure only records it', async () => {
    let mode: QuotaEnforcementMode = 'Enforce';
    const { quotas, wouldDeny } = buildQuotas({
      modeSource: { current: async () => mode, currentFor: async () => mode },
      limits: { recordingMinutesPerPeriod: 5 },
    });
    const tenantId = randomUUID();

    const denied = await quotas.reserveRecording({ tenantId, sessionId: randomUUID(), capMinutes: 10 });
    expect(denied.isSuccess).toBe(false);

    mode = 'Measure';
    const measured = await quotas.reserveRecording({ tenantId, sessionId: randomUUID(), capMinutes: 10 });
    expect(measured.isSuccess).toBe(true);
    expect(wouldDeny).toHaveLength(1);
  });
});
