import { describe, expect, it } from 'vitest';
import { randomUUID } from 'node:crypto';
import {
  CommunicationQuotaPolicy,
  CommunicationQuotaPolicyErrorCodes,
  defaultKeyModes,
} from '../../src/domain/usage/communication-quota-policy.js';

const now = new Date('2026-11-30T12:00:00Z');
const actor = randomUUID();

describe('CommunicationQuotaPolicy', () => {
  it('starts measuring, never saved and without changes', () => {
    const policy = CommunicationQuotaPolicy.createDefault(now);

    expect(policy.mode).toBe('Measure');
    expect(policy.toSnapshot()).toMatchObject({ version: 0, updatedByUserId: null });
    expect(policy.pendingChanges()).toEqual([]);
  });

  it('startEnforcing records before, after, reason, actor and time', () => {
    const policy = CommunicationQuotaPolicy.createDefault(now);

    const result = policy.startEnforcing('  Plans are live  ', actor, now);

    expect(result.isSuccess).toBe(true);
    expect(policy.mode).toBe('Enforce');
    expect(policy.toSnapshot()).toMatchObject({ updatedByUserId: actor, updatedAtUtc: now });
    expect(policy.pendingChanges()).toEqual([
      { setting: 'Mode', before: 'Measure', after: 'Enforce', reason: 'Plans are live', changedByUserId: actor, atUtc: now },
    ]);
  });

  it('turnOff and backToMeasuring move between the three modes', () => {
    const policy = CommunicationQuotaPolicy.createDefault(now);

    expect(policy.turnOff('Rollback', actor, now).isSuccess).toBe(true);
    expect(policy.mode).toBe('Off');
    expect(policy.backToMeasuring('Measure again', actor, now).isSuccess).toBe(true);
    expect(policy.mode).toBe('Measure');
    expect(policy.pendingChanges().map((c) => `${c.before}->${c.after}`)).toEqual(['Measure->Off', 'Off->Measure']);
  });

  it.each([
    ['', CommunicationQuotaPolicyErrorCodes.ReasonRequired],
    ['   ', CommunicationQuotaPolicyErrorCodes.ReasonRequired],
    ['x'.repeat(501), CommunicationQuotaPolicyErrorCodes.ReasonTooLong],
  ])('a change without a valid reason fails and changes nothing (%#)', (reason, code) => {
    const policy = CommunicationQuotaPolicy.createDefault(now);

    const result = policy.startEnforcing(reason, actor, now);

    expect(result.isSuccess).toBe(false);
    if (!result.isSuccess) expect(result.error.code).toBe(code);
    expect(policy.mode).toBe('Measure');
    expect(policy.pendingChanges()).toEqual([]);
  });

  it('a change without the platform admin fails', () => {
    const result = CommunicationQuotaPolicy.createDefault(now).turnOff('Rollback', '', now);

    expect(result.isSuccess).toBe(false);
    if (!result.isSuccess) expect(result.error.code).toBe(CommunicationQuotaPolicyErrorCodes.ActorRequired);
  });

  it('asking for the current mode is not a change', () => {
    const policy = CommunicationQuotaPolicy.createDefault(now);

    const result = policy.backToMeasuring('Same', actor, now);

    expect(result.isSuccess).toBe(false);
    if (!result.isSuccess) expect(result.error.code).toBe(CommunicationQuotaPolicyErrorCodes.NoChange);
    expect(policy.pendingChanges()).toEqual([]);
  });

  it('rehydrates the stored row with its version', () => {
    const policy = CommunicationQuotaPolicy.rehydrate({
      id: 'global',
      mode: 'Enforce',
      keyModes: defaultKeyModes(),
      version: 3,
      updatedAtUtc: now,
      updatedByUserId: actor,
    });

    expect(policy.mode).toBe('Enforce');
    expect(policy.version).toBe(3);
  });
});
