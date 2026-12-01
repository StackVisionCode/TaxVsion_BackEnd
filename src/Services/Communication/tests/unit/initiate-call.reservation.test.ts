import { randomUUID } from 'node:crypto';
import { describe, expect, it } from 'vitest';
import type { Call, CallSnapshot } from '../../src/domain/calls/call.js';
import type { CallRepository } from '../../src/application/ports/call-repository.js';
import type {
  IdempotencyReservation,
  IdempotencyStore,
} from '../../src/application/ports/idempotency-store.js';
import type {
  TenantCommunicationSettingsSnapshot,
  TenantSettingsProvider,
} from '../../src/application/ports/tenant-settings-provider.js';
import { initiateCall } from '../../src/application/use-cases/initiate-call.js';
import { respondToCall } from '../../src/application/use-cases/respond-to-call.js';
import { endCall } from '../../src/application/use-cases/end-call.js';
import type { ConversationRepository } from '../../src/application/ports/conversation-repository.js';
import { FakeEffectiveSettingsResolver } from '../helpers/fake-effective-settings.js';
import { RecordingEmitter, RecordingPublisher } from '../helpers/fake-meeting-runtime.js';
import { buildQuotas } from '../helpers/fake-communication-quotas.js';

const concurrentKey = 'communication.max_concurrent_calls';
const monthlyKey = 'communication.max_monthly_minutes';

class Calls {
  readonly saved = new Map<string, Call>();
  async save(call: Call): Promise<void> {
    this.saved.set(call.toSnapshot().id, call);
  }
  async findById(_t: string, id: string): Promise<Call | null> {
    return this.saved.get(id) ?? null;
  }
  // Conteo viejo: no ve las llamadas que se están creando a la vez (PB-07).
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
  constructor(
    private readonly plan: {
      maxConcurrentCalls?: number;
      maxMonthlyMinutes?: number;
      maxCallMinutes?: number;
    },
  ) {
    super();
  }
  override async resolve(tenantId: string) {
    const base = await super.resolve(tenantId);
    return {
      ...base,
      calls: {
        ...base.calls,
        maxConcurrentCalls: this.plan.maxConcurrentCalls ?? null,
        maxMonthlyMinutes: this.plan.maxMonthlyMinutes ?? null,
        maxCallMinutes: this.plan.maxCallMinutes ?? null,
      },
    };
  }
}

function command(tenantId: string) {
  return {
    tenantId,
    correlationId: randomUUID(),
    clientKey: randomUUID(),
    // Video: solo las llamadas con video reservan minutos del mes.
    kind: 'Video' as const,
    caller: { userId: randomUUID(), displayName: 'Caller', actorType: 'TenantEmployee' },
    callee: { userId: randomUUID(), displayName: 'Callee', actorType: 'TenantEmployee' },
  };
}

function deps(calls: Calls, plan: ConstructorParameters<typeof PlanResolver>[0], quotas: unknown) {
  return {
    calls: calls.asRepository(),
    idempotency,
    publisher: new RecordingPublisher(),
    settings,
    effectiveSettings: new PlanResolver(plan),
    quotas,
  } as Parameters<typeof initiateCall>[1];
}

describe('initiate call with reservation (PB-07)', () => {
  it('two simultaneous starts never pass the concurrent limit', async () => {
    const calls = new Calls();
    const { quotas, ledger } = buildQuotas({ mode: 'Measure' });
    const tenantId = randomUUID();
    const d = deps(calls, { maxConcurrentCalls: 1 }, quotas);

    const results = await Promise.all([
      initiateCall(command(tenantId), d),
      initiateCall(command(tenantId), d),
    ]);

    expect(results.filter((r) => r.isSuccess)).toHaveLength(1);
    const denied = results.find((r) => !r.isSuccess);
    expect(denied && !denied.isSuccess && denied.error).toMatchObject({
      code: 'Call.LimitReached',
      message: 'concurrent',
      params: { variant: 'concurrent', key: concurrentKey, limit: 1, used: 1 },
    });
    expect(calls.saved.size).toBe(1);
    expect((await ledger.getUsage(tenantId, concurrentKey, 'ongoing')).reserved).toBe(1);
  });

  it('reserves the maximum call length at start and keeps the actual minutes at the end', async () => {
    const calls = new Calls();
    const { quotas, ledger } = buildQuotas();
    const tenantId = randomUUID();
    const cmd = command(tenantId);
    const started = await initiateCall(
      cmd,
      deps(calls, { maxMonthlyMinutes: 100, maxCallMinutes: 30 }, quotas),
    );
    if (!started.isSuccess) throw new Error(started.error.code);

    const period = (await quotas.currentPeriod(tenantId)).key;
    expect((await ledger.getUsage(tenantId, monthlyKey, period)).reserved).toBe(30);

    const call = calls.saved.get(started.value.callId);
    if (!call) throw new Error('call not saved');
    call.accept({
      byUserId: cmd.callee.userId,
      calleeDisplayName: 'Callee',
      now: new Date(Date.now() - 125_000),
    });
    call.markActive(new Date(Date.now() - 125_000));
    const ended = await endCall(
      {
        tenantId,
        correlationId: randomUUID(),
        clientKey: randomUUID(),
        callId: started.value.callId,
        actorUserId: cmd.caller.userId,
      },
      {
        calls: calls.asRepository(),
        conversations: {} as ConversationRepository,
        idempotency,
        publisher: new RecordingPublisher(),
        emitter: new RecordingEmitter(),
        quotas,
      } as Parameters<typeof endCall>[1],
    );
    expect(ended.isSuccess).toBe(true);

    expect(await ledger.getUsage(tenantId, monthlyKey, period)).toMatchObject({ used: 3, reserved: 0 });
    expect((await ledger.getUsage(tenantId, concurrentKey, 'ongoing')).reserved).toBe(0);
  });

  it('does not start when the remaining minutes cannot hold the maximum call length', async () => {
    const calls = new Calls();
    const { quotas } = buildQuotas();
    const tenantId = randomUUID();
    const d = deps(calls, { maxMonthlyMinutes: 50, maxCallMinutes: 30 }, quotas);

    expect((await initiateCall(command(tenantId), d)).isSuccess).toBe(true);
    const denied = await initiateCall(command(tenantId), d);

    expect(!denied.isSuccess && denied.error).toMatchObject({
      code: 'Call.LimitReached',
      message: 'monthly',
      params: { variant: 'monthly', key: monthlyKey, limit: 50, used: 30 },
    });
    expect(!denied.isSuccess && typeof denied.error.params?.['resetsAtUtc']).toBe('string');
  });

  it('a rejected call gives its minutes and its slot back', async () => {
    const calls = new Calls();
    const { quotas, ledger } = buildQuotas();
    const tenantId = randomUUID();
    const cmd = command(tenantId);
    const started = await initiateCall(
      cmd,
      deps(calls, { maxConcurrentCalls: 1, maxMonthlyMinutes: 100, maxCallMinutes: 30 }, quotas),
    );
    if (!started.isSuccess) throw new Error(started.error.code);

    await respondToCall(
      {
        tenantId,
        correlationId: randomUUID(),
        clientKey: randomUUID(),
        callId: started.value.callId,
        actorUserId: cmd.callee.userId,
        actorDisplayName: 'Callee',
        action: 'reject',
      },
      {
        calls: calls.asRepository(),
        idempotency,
        publisher: new RecordingPublisher(),
        emitter: new RecordingEmitter(),
        quotas,
      } as unknown as Parameters<typeof respondToCall>[1],
    );

    const period = (await quotas.currentPeriod(tenantId)).key;
    expect(await ledger.getUsage(tenantId, monthlyKey, period)).toMatchObject({ used: 0, reserved: 0 });
    expect((await ledger.getUsage(tenantId, concurrentKey, 'ongoing')).reserved).toBe(0);
  });

  it('with the switch Off the previous count still applies and nothing is reserved', async () => {
    const calls = new Calls();
    const { quotas, ledger } = buildQuotas({ mode: 'Off' });
    const tenantId = randomUUID();
    const d = deps(calls, { maxConcurrentCalls: 1 }, quotas);

    await initiateCall(command(tenantId), d);
    await initiateCall(command(tenantId), d);

    expect(calls.saved.size).toBe(2);
    expect((await ledger.getUsage(tenantId, concurrentKey, 'ongoing')).reserved).toBe(0);
  });
});
