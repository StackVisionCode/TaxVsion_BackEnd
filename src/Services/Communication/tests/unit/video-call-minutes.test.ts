import { randomUUID } from 'node:crypto';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { Call, videoSecondsOf, type CallSnapshot } from '../../src/domain/calls/call.js';
import type { CallRepository } from '../../src/application/ports/call-repository.js';
import type { IdempotencyReservation, IdempotencyStore } from '../../src/application/ports/idempotency-store.js';
import type {
  TenantCommunicationSettingsSnapshot,
  TenantSettingsProvider,
} from '../../src/application/ports/tenant-settings-provider.js';
import type { ConversationRepository } from '../../src/application/ports/conversation-repository.js';
import { initiateCall } from '../../src/application/use-cases/initiate-call.js';
import { endCall } from '../../src/application/use-cases/end-call.js';
import { upgradeCallToVideo } from '../../src/application/use-cases/upgrade-call-to-video.js';
import { FakeEffectiveSettingsResolver } from '../helpers/fake-effective-settings.js';
import { RecordingEmitter, RecordingPublisher } from '../helpers/fake-meeting-runtime.js';
import { buildQuotas } from '../helpers/fake-communication-quotas.js';

const monthlyKey = 'communication.max_monthly_minutes';

class Calls {
  readonly saved = new Map<string, Call>();
  async save(call: Call): Promise<void> {
    this.saved.set(call.toSnapshot().id, call);
  }
  async findById(_t: string, id: string): Promise<Call | null> {
    return this.saved.get(id) ?? null;
  }
  async countOpenForTenant(): Promise<number> {
    return 0;
  }
  async listRecentForCustomer(): Promise<CallSnapshot[]> {
    return [];
  }
  asRepository(): CallRepository {
    return this as unknown as CallRepository;
  }
}

const idempotency: IdempotencyStore = {
  async tryReserve<T>(): Promise<IdempotencyReservation<T>> {
    return { status: 'fresh', token: randomUUID() };
  },
  async commit(): Promise<void> {},
  async release(): Promise<void> {},
};

const settings: TenantSettingsProvider = {
  async get(tenantId: string): Promise<TenantCommunicationSettingsSnapshot> {
    return {
      tenantId,
      chatEnabled: true,
      employeeToEmployeeChatEnabled: true,
      restrictCustomerChatToAssignedPreparer: false,
      screenshotsEnabled: true,
    };
  },
};

class PlanResolver extends FakeEffectiveSettingsResolver {
  constructor(private readonly plan: { maxMonthlyMinutes: number; maxCallMinutes: number }) {
    super();
  }
  override async resolve(tenantId: string) {
    const base = await super.resolve(tenantId);
    return {
      ...base,
      calls: { ...base.calls, maxConcurrentCalls: null, ...this.plan },
    };
  }
}

const plan = { maxMonthlyMinutes: 30, maxCallMinutes: 30 };

function command(tenantId: string, kind: 'Audio' | 'Video') {
  return {
    tenantId,
    correlationId: randomUUID(),
    clientKey: randomUUID(),
    kind,
    caller: { userId: randomUUID(), displayName: 'Caller', actorType: 'TenantEmployee' },
    callee: { userId: randomUUID(), displayName: 'Callee', actorType: 'TenantEmployee' },
  };
}

function world(mode: 'Enforce' | 'Off' = 'Enforce', secondsUsed = 0) {
  const calls = new Calls();
  const { quotas, ledger } = buildQuotas({ mode });
  const effectiveSettings = new PlanResolver(plan);
  const callUsage = { addSeconds: vi.fn(async () => undefined), secondsThisPeriod: async () => secondsUsed };
  const base = { calls: calls.asRepository(), idempotency, publisher: new RecordingPublisher(), quotas, callUsage };
  return {
    calls,
    quotas,
    ledger,
    callUsage,
    initiate: { ...base, settings, effectiveSettings } as Parameters<typeof initiateCall>[1],
    upgrade: { ...base, emitter: new RecordingEmitter(), effectiveSettings } as Parameters<typeof upgradeCallToVideo>[1],
    end: {
      ...base,
      conversations: {} as ConversationRepository,
      emitter: new RecordingEmitter(),
    } as Parameters<typeof endCall>[1],
  };
}

async function startActive(w: ReturnType<typeof world>, tenantId: string, kind: 'Audio' | 'Video') {
  const cmd = command(tenantId, kind);
  const started = await initiateCall(cmd, w.initiate);
  if (!started.isSuccess) throw new Error(started.error.code);
  const call = w.calls.saved.get(started.value.callId);
  if (!call) throw new Error('call not saved');
  call.accept({ byUserId: cmd.callee.userId, calleeDisplayName: 'Callee' });
  call.markActive();
  return { cmd, callId: started.value.callId, call };
}

function end(w: ReturnType<typeof world>, tenantId: string, callId: string, userId: string) {
  return endCall(
    { tenantId, correlationId: randomUUID(), clientKey: randomUUID(), callId, actorUserId: userId },
    w.end,
  );
}

function upgrade(w: ReturnType<typeof world>, tenantId: string, callId: string, userId: string) {
  return upgradeCallToVideo(
    { tenantId, correlationId: randomUUID(), clientKey: randomUUID(), callId, actorUserId: userId },
    w.upgrade,
  );
}

afterEach(() => {
  vi.useRealTimers();
});

describe('Video call minutes (communication.max_monthly_minutes)', () => {
  it('counts the whole call when it starts as video and nothing when it stays audio', () => {
    const t0 = new Date('2026-12-01T10:00:00Z');
    const video = created({
      tenantId: randomUUID(),
      kind: 'Video',
      caller: { userId: 'a', displayName: 'A' },
      callee: { userId: 'b', displayName: 'B' },
      now: t0,
    });
    video.accept({ byUserId: 'b', calleeDisplayName: 'B', now: t0 });
    video.markActive(t0);
    video.end({ byUserId: 'a', now: new Date(t0.getTime() + 125_000) });
    expect(videoSecondsOf(video.toSnapshot())).toBe(125);

    const audio = created({
      tenantId: randomUUID(),
      kind: 'Audio',
      caller: { userId: 'a', displayName: 'A' },
      callee: { userId: 'b', displayName: 'B' },
      now: t0,
    });
    audio.accept({ byUserId: 'b', calleeDisplayName: 'B', now: t0 });
    audio.markActive(t0);
    audio.end({ byUserId: 'a', now: new Date(t0.getTime() + 125_000) });
    expect(videoSecondsOf(audio.toSnapshot())).toBe(0);
  });

  it('counts only the minutes after the camera was turned on', () => {
    const t0 = new Date('2026-12-01T10:00:00Z');
    const call = created({
      tenantId: randomUUID(),
      kind: 'Audio',
      caller: { userId: 'a', displayName: 'A' },
      callee: { userId: 'b', displayName: 'B' },
      now: t0,
    });
    call.accept({ byUserId: 'b', calleeDisplayName: 'B', now: t0 });
    call.markActive(t0);
    call.upgradeToVideo({ actorUserId: 'a', now: new Date(t0.getTime() + 60_000) });
    call.end({ byUserId: 'a', now: new Date(t0.getTime() + 185_000) });

    expect(videoSecondsOf(call.toSnapshot())).toBe(125);
  });

  it('an audio call starts even when the video minutes are used up and reserves none', async () => {
    const w = world();
    const tenantId = randomUUID();
    await startActive(w, tenantId, 'Video');

    const audio = await initiateCall(command(tenantId, 'Audio'), w.initiate);
    const video = await initiateCall(command(tenantId, 'Video'), w.initiate);

    expect(audio.isSuccess).toBe(true);
    expect(!video.isSuccess && video.error).toMatchObject({ code: 'Call.LimitReached', message: 'monthly' });
    const period = (await w.quotas.currentPeriod(tenantId)).key;
    expect((await w.ledger.getUsage(tenantId, monthlyKey, period)).reserved).toBe(30);
  });

  it('with the switch Off an audio call does not look at the monthly minutes', async () => {
    const w = world('Off', 30 * 60);
    const tenantId = randomUUID();

    expect((await initiateCall(command(tenantId, 'Audio'), w.initiate)).isSuccess).toBe(true);
    const video = await initiateCall(command(tenantId, 'Video'), w.initiate);
    expect(!video.isSuccess && video.error).toMatchObject({ code: 'Call.LimitReached', message: 'monthly' });
  });

  it('an audio call that ends uses no video minutes', async () => {
    vi.useFakeTimers({ toFake: ['Date'] });
    vi.setSystemTime(new Date('2026-12-01T10:00:00Z'));
    const w = world();
    const tenantId = randomUUID();
    const { cmd, callId } = await startActive(w, tenantId, 'Audio');

    vi.setSystemTime(new Date('2026-12-01T10:02:05Z'));
    expect((await end(w, tenantId, callId, cmd.caller.userId)).isSuccess).toBe(true);

    const period = (await w.quotas.currentPeriod(tenantId)).key;
    expect(await w.ledger.getUsage(tenantId, monthlyKey, period)).toMatchObject({ used: 0, reserved: 0 });
    expect(w.callUsage.addSeconds).toHaveBeenCalledWith(expect.objectContaining({ seconds: 0 }));
  });

  it('turning the camera on counts the call from that moment', async () => {
    vi.useFakeTimers({ toFake: ['Date'] });
    vi.setSystemTime(new Date('2026-12-01T10:00:00Z'));
    const w = world();
    const tenantId = randomUUID();
    const { cmd, callId } = await startActive(w, tenantId, 'Audio');

    vi.setSystemTime(new Date('2026-12-01T10:01:00Z'));
    expect((await upgrade(w, tenantId, callId, cmd.caller.userId)).isSuccess).toBe(true);
    vi.setSystemTime(new Date('2026-12-01T10:03:05Z'));
    expect((await end(w, tenantId, callId, cmd.caller.userId)).isSuccess).toBe(true);

    const period = (await w.quotas.currentPeriod(tenantId)).key;
    expect(await w.ledger.getUsage(tenantId, monthlyKey, period)).toMatchObject({ used: 3, reserved: 0 });
    expect(w.callUsage.addSeconds).toHaveBeenCalledWith(expect.objectContaining({ seconds: 125 }));
  });

  it('the camera cannot be turned on when the video minutes are used up', async () => {
    const w = world();
    const tenantId = randomUUID();
    await startActive(w, tenantId, 'Video');
    const { cmd, callId } = await startActive(w, tenantId, 'Audio');

    const denied = await upgrade(w, tenantId, callId, cmd.caller.userId);

    expect(!denied.isSuccess && denied.error).toMatchObject({ code: 'Call.LimitReached', message: 'monthly' });
    expect(w.calls.saved.get(callId)?.toSnapshot().kind).toBe('Audio');
  });
});

function created(input: Parameters<typeof Call.initiate>[0]): Call {
  const result = Call.initiate(input);
  if (!result.isSuccess) throw new Error(result.error.code);
  return result.value;
}
