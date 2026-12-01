import { randomUUID } from 'node:crypto';
import { describe, expect, it } from 'vitest';
import { CachedQuotaModeReader } from '../../src/application/services/cached-quota-mode-reader.js';
import { QuotaModeAnnouncer } from '../../src/application/services/quota-mode-announcer.js';
import { changeQuotaPolicyMode } from '../../src/application/use-cases/communication-quota-policy-use-cases.js';
import type { QuotaEnforcementModeChangedEvent } from '../../src/contracts/events/quota-mode-events.js';
import { CommunicationQuotaKeys } from '../../src/domain/usage/communication-quota.js';
import { CommunicationQuotaPolicy } from '../../src/domain/usage/communication-quota-policy.js';
import { buildQuotas } from '../helpers/fake-communication-quotas.js';
import { InMemoryQuotaPolicyRepository } from '../helpers/in-memory-quota-policy-repository.js';

const recording = CommunicationQuotaKeys.RecordingMinutes;
const transcript = CommunicationQuotaKeys.TranscriptMinutes;
const meetings = CommunicationQuotaKeys.ConcurrentMeetings;

function announcerOver(policies: InMemoryQuotaPolicyRepository) {
  const published: QuotaEnforcementModeChangedEvent[] = [];
  const announcer = new QuotaModeAnnouncer({
    publisher: { enqueue: async (event) => void published.push(event as QuotaEnforcementModeChangedEvent) },
    policies,
    platformTenantId: randomUUID(),
  });
  const byKey = () => Object.fromEntries(published.map((event) => [event.key, event.mode]));
  return { announcer, published, byKey };
}

// Decisión del dueño (2026-12-01): grabación y transcripción se hacen cumplir por defecto; reuniones siguen midiendo.
describe('Recording and transcript minutes enforced by default', () => {
  it('the default policy enforces recording and transcript and only measures meetings', () => {
    const policy = CommunicationQuotaPolicy.createDefault();

    expect(policy.modeFor(recording)).toBe('Enforce');
    expect(policy.modeFor(transcript)).toBe('Enforce');
    expect(policy.modeFor(meetings)).toBe('Measure');
  });

  it('without a stored row the reader enforces recording and transcript; Off still turns everything off', async () => {
    const policies = new InMemoryQuotaPolicyRepository();
    const reader = new CachedQuotaModeReader(policies);

    expect(await reader.currentFor(recording)).toBe('Enforce');
    expect(await reader.currentFor(transcript)).toBe('Enforce');
    expect(await reader.currentFor(meetings)).toBe('Measure');

    policies.row = { ...CommunicationQuotaPolicy.createDefault().toSnapshot(), mode: 'Off', version: 1 };
    reader.invalidate();
    expect(await reader.currentFor(recording)).toBe('Off');
  });

  it('a new recording or transcript stops at the limit with a clear error; meetings are only measured', async () => {
    const policies = new InMemoryQuotaPolicyRepository();
    const { quotas, wouldDeny } = buildQuotas({
      modeSource: new CachedQuotaModeReader(policies),
      limits: { recordingMinutesPerPeriod: 30, transcriptMinutesPerPeriod: 10, maxConcurrentMeetings: 1 },
    });
    const tenantId = randomUUID();

    expect((await quotas.reserveRecording({ tenantId, sessionId: randomUUID(), capMinutes: 30 })).isSuccess).toBe(true);
    const denied = await quotas.reserveRecording({ tenantId, sessionId: randomUUID(), capMinutes: 30 });
    expect(!denied.isSuccess && denied.error).toMatchObject({
      code: 'Communication.Quota.RecordingMinutesExceeded',
      params: { key: recording, limit: 30, used: 30 },
    });

    const noTranscript = await quotas.reserveTranscript({ tenantId, operationId: randomUUID(), seconds: 11 * 60 });
    expect(!noTranscript.isSuccess && noTranscript.error.code).toBe('Communication.Quota.TranscriptMinutesExceeded');

    await quotas.reserveMeeting({ tenantId, meetingId: randomUUID(), maxDurationMinutes: 60 });
    const second = await quotas.reserveMeeting({ tenantId, meetingId: randomUUID(), maxDurationMinutes: 60 });
    expect(second.isSuccess).toBe(true);
    expect(wouldDeny.map((entry) => entry.key)).toEqual([meetings]);
  });

  it('at start-up it announces Enforce for recording and transcript and Measure for meetings', async () => {
    const { announcer, published, byKey } = announcerOver(new InMemoryQuotaPolicyRepository());

    await announcer.announceCurrent();

    expect(byKey()).toMatchObject({ [recording]: 'Enforce', [transcript]: 'Enforce', [meetings]: 'Measure' });
    const recordingEvent = published.find((event) => event.key === recording);
    expect(recordingEvent?.changedAtUtc).toBe('2026-12-01T00:00:00.000Z');
  });

  it('a platform admin can move one of them back to Measure with a reason, with history and announcement', async () => {
    const policies = new InMemoryQuotaPolicyRepository();
    const reader = new CachedQuotaModeReader(policies);
    const { announcer, byKey } = announcerOver(policies);

    const changed = await changeQuotaPolicyMode(
      { key: recording, mode: 'Measure', reason: 'Recorder incident', actorUserId: randomUUID() },
      { quotaPolicies: policies, quotaMode: reader, quotaModeAnnouncer: announcer },
    );

    expect(changed.isSuccess).toBe(true);
    expect(changed.isSuccess && changed.value.keyModes).toEqual({ [recording]: 'Measure', [transcript]: 'Enforce' });
    expect(await reader.currentFor(recording)).toBe('Measure');
    expect(await reader.currentFor(transcript)).toBe('Enforce');
    expect(policies.changes.at(-1)).toMatchObject({ setting: recording, before: 'Enforce', after: 'Measure' });
    expect(byKey()[recording]).toBe('Measure');
  });

  it('one key cannot be turned Off on its own', async () => {
    const policy = CommunicationQuotaPolicy.createDefault();

    const result = policy.changeKeyMode(transcript, 'Off', 'No', randomUUID());

    expect(!result.isSuccess && result.error.code).toBe('QuotaPolicy.KeyModeNotAllowed');
  });
});
