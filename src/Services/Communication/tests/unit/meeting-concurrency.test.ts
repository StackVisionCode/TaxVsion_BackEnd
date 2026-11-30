import { randomUUID } from 'node:crypto';
import { describe, expect, it } from 'vitest';
import { Meeting } from '../../src/domain/meetings/meeting.js';
import { endMeeting, startMeeting } from '../../src/application/use-cases/meeting-lifecycle.js';
import { buildMeetingRuntime } from '../helpers/fake-meeting-runtime.js';
import { buildQuotas } from '../helpers/fake-communication-quotas.js';

const key = 'communication.max_concurrent_meetings';

function scheduleIn(runtime: ReturnType<typeof buildMeetingRuntime>, tenantId: string) {
  const host = { userId: randomUUID(), displayName: 'Host' };
  const scheduled = Meeting.schedule({ tenantId, title: 'Review', host, requireWaitingRoom: false });
  if (!scheduled.isSuccess) throw new Error(scheduled.error.message);
  runtime.repository.meetings.set(scheduled.value.id, scheduled.value);
  return { meetingId: scheduled.value.id, hostUserId: host.userId };
}

function start(
  runtime: ReturnType<typeof buildMeetingRuntime>,
  tenantId: string,
  meeting: { meetingId: string; hostUserId: string },
  quotas: unknown,
) {
  return startMeeting({ tenantId, correlationId: runtime.correlationId, ...meeting }, {
    ...runtime.deps,
    quotas,
  } as Parameters<typeof startMeeting>[1]);
}

describe('meeting concurrency (communication.max_concurrent_meetings)', () => {
  it('with the limit reached a second meeting does not start, and ending one frees the slot', async () => {
    const runtime = buildMeetingRuntime();
    const { quotas, ledger } = buildQuotas({ limits: { maxConcurrentMeetings: 1 } });
    const tenantId = randomUUID();
    const first = scheduleIn(runtime, tenantId);
    const second = scheduleIn(runtime, tenantId);

    expect((await start(runtime, tenantId, first, quotas)).isSuccess).toBe(true);
    const denied = await start(runtime, tenantId, second, quotas);

    expect(!denied.isSuccess && denied.error).toMatchObject({
      code: 'Communication.Concurrency.MeetingsExceeded',
      params: { key, limit: 1, used: 1 },
    });
    expect(runtime.repository.meetings.get(second.meetingId)?.status).toBe('Scheduled');

    const ended = await endMeeting(
      {
        tenantId,
        correlationId: runtime.correlationId,
        meetingId: first.meetingId,
        byUserId: first.hostUserId,
      },
      { ...runtime.deps, quotas } as Parameters<typeof endMeeting>[1],
    );
    expect(ended.isSuccess).toBe(true);
    expect((await ledger.getUsage(tenantId, key, 'ongoing')).reserved).toBe(0);
    expect((await start(runtime, tenantId, second, quotas)).isSuccess).toBe(true);
  });

  it('in Measure the meeting starts anyway and the would-be denial is recorded', async () => {
    const runtime = buildMeetingRuntime();
    const { quotas, wouldDeny } = buildQuotas({ limits: { maxConcurrentMeetings: 1 }, mode: 'Measure' });
    const tenantId = randomUUID();

    expect((await start(runtime, tenantId, scheduleIn(runtime, tenantId), quotas)).isSuccess).toBe(true);
    expect((await start(runtime, tenantId, scheduleIn(runtime, tenantId), quotas)).isSuccess).toBe(true);

    expect(wouldDeny).toEqual([expect.objectContaining({ tenantId, key, limit: 1, used: 1 })]);
  });

  it('a meeting that never closes frees its slot when the reservation expires', async () => {
    const runtime = buildMeetingRuntime();
    let now = new Date('2026-11-20T10:00:00Z');
    const { quotas, ledger, store } = buildQuotas({ limits: { maxConcurrentMeetings: 1 }, now: () => now });
    const tenantId = randomUUID();
    const meeting = scheduleIn(runtime, tenantId);

    await start(runtime, tenantId, meeting, quotas);
    const reservation = await store.findReservation(tenantId, key, meeting.meetingId);
    expect(reservation?.expiresAtUtc?.getTime()).toBeGreaterThan(now.getTime() + 60 * 60_000);

    now = new Date((reservation?.expiresAtUtc?.getTime() ?? 0) + 1_000);
    await quotas.maintain(now);

    expect((await ledger.getUsage(tenantId, key, 'ongoing')).reserved).toBe(0);
  });

  it('without a limit (unlimited) meetings still count', async () => {
    const runtime = buildMeetingRuntime();
    const { quotas, ledger } = buildQuotas();
    const tenantId = randomUUID();

    await start(runtime, tenantId, scheduleIn(runtime, tenantId), quotas);
    await start(runtime, tenantId, scheduleIn(runtime, tenantId), quotas);

    expect((await ledger.getUsage(tenantId, key, 'ongoing')).reserved).toBe(2);
  });
});
