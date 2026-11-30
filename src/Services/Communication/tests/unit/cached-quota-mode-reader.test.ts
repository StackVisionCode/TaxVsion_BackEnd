import { describe, expect, it } from 'vitest';
import { randomUUID } from 'node:crypto';
import { CachedQuotaModeReader } from '../../src/application/services/cached-quota-mode-reader.js';
import { changeQuotaPolicyMode } from '../../src/application/use-cases/communication-quota-policy-use-cases.js';
import { CommunicationQuotaPolicy } from '../../src/domain/usage/communication-quota-policy.js';
import { InMemoryQuotaPolicyRepository } from '../helpers/in-memory-quota-policy-repository.js';

describe('CachedQuotaModeReader', () => {
  it('without a stored row the mode is Measure', async () => {
    const reader = new CachedQuotaModeReader(new InMemoryQuotaPolicyRepository());

    expect(await reader.current()).toBe('Measure');
  });

  it('reads the row once within 30 seconds and again after it expires', async () => {
    const policies = new InMemoryQuotaPolicyRepository();
    let clock = new Date('2026-11-30T12:00:00Z').getTime();
    const reader = new CachedQuotaModeReader(policies, () => clock);

    await reader.current();
    clock += 29_000;
    await reader.current();
    expect(policies.reads).toBe(1);

    clock += 2_000;
    await reader.current();
    expect(policies.reads).toBe(2);
  });

  it('a change on this instance is seen at once (cache invalidated)', async () => {
    const policies = new InMemoryQuotaPolicyRepository();
    const reader = new CachedQuotaModeReader(policies);
    expect(await reader.current()).toBe('Measure');

    const changed = await changeQuotaPolicyMode(
      { mode: 'Enforce', reason: 'Plans are live', actorUserId: randomUUID() },
      { quotaPolicies: policies, quotaMode: reader },
    );

    expect(changed.isSuccess).toBe(true);
    expect(await reader.current()).toBe('Enforce');
  });

  it('a stored row with another mode wins over the default', async () => {
    const policies = new InMemoryQuotaPolicyRepository();
    policies.row = { ...CommunicationQuotaPolicy.createDefault().toSnapshot(), mode: 'Off', version: 1 };

    expect(await new CachedQuotaModeReader(policies).current()).toBe('Off');
  });
});

describe('changeQuotaPolicyMode', () => {
  it('saves the first change and leaves history', async () => {
    const policies = new InMemoryQuotaPolicyRepository();
    const actor = randomUUID();

    const result = await changeQuotaPolicyMode(
      { mode: 'Off', reason: 'Rollback', actorUserId: actor },
      { quotaPolicies: policies, quotaMode: new CachedQuotaModeReader(policies) },
    );

    expect(result.isSuccess).toBe(true);
    if (result.isSuccess) expect(result.value).toMatchObject({ mode: 'Off', updatedBy: actor });
    expect(policies.row).toMatchObject({ mode: 'Off', version: 1 });
    expect(policies.changes).toMatchObject([{ setting: 'Mode', before: 'Measure', after: 'Off', reason: 'Rollback' }]);
  });

  it('two admins saving the same version: the second gets a conflict', async () => {
    const policies = new InMemoryQuotaPolicyRepository();
    const stale = CommunicationQuotaPolicy.createDefault();
    await changeQuotaPolicyMode(
      { mode: 'Enforce', reason: 'First', actorUserId: randomUUID() },
      { quotaPolicies: policies, quotaMode: new CachedQuotaModeReader(policies) },
    );

    stale.turnOff('Second', randomUUID(), new Date());
    const second = await policies.save(stale);

    expect(second.isSuccess).toBe(false);
    if (!second.isSuccess) expect(second.error.code).toBe('QuotaPolicy.ConcurrencyConflict');
  });

  it('without a reason nothing is saved', async () => {
    const policies = new InMemoryQuotaPolicyRepository();

    const result = await changeQuotaPolicyMode(
      { mode: 'Enforce', reason: ' ', actorUserId: randomUUID() },
      { quotaPolicies: policies, quotaMode: new CachedQuotaModeReader(policies) },
    );

    expect(result.isSuccess).toBe(false);
    expect(policies.row).toBeNull();
  });
});
