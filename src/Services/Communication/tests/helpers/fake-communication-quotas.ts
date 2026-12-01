import {
  CommunicationQuotas,
  type QuotaWouldDeny,
} from '../../src/application/services/communication-quotas.js';
import type { QuotaModeSource } from '../../src/application/services/cached-quota-mode-reader.js';
import { QuotaLedger } from '../../src/application/services/quota-ledger.js';
import { UsageSummaryPublisher } from '../../src/application/services/usage-summary-publisher.js';
import type { QuotaEnforcementMode } from '../../src/domain/usage/quota-enforcement-mode.js';
import type { TenantCommunicationLimitsSnapshot } from '../../src/domain/settings/tenant-communication-limits.js';
import { InMemoryQuotaLedgerStore } from './in-memory-quota-ledger-store.js';
import { RecordingPublisher } from './fake-meeting-runtime.js';

export interface FakeQuotaLimits {
  readonly recordingMinutesPerPeriod?: number | null;
  readonly transcriptMinutesPerPeriod?: number | null;
  readonly maxConcurrentMeetings?: number | null;
  readonly usagePeriodAnchorUtc?: Date | null;
}

/** Cuotas de Communication con el libro en memoria y límites fijos por oficina. */
export function buildQuotas(
  input: { limits?: FakeQuotaLimits; mode?: QuotaEnforcementMode; modeSource?: QuotaModeSource; now?: () => Date } = {},
) {
  const store = new InMemoryQuotaLedgerStore();
  const clock = input.now ?? (() => new Date());
  const ledger = new QuotaLedger(store, clock);
  const publisher = new RecordingPublisher();
  const wouldDeny: QuotaWouldDeny[] = [];
  const quotas = new CommunicationQuotas({
    ledger,
    limits: { findByTenantId: async (tenantId: string) => limitsOf(tenantId, input.limits ?? {}) },
    timeZones: { find: async () => null },
    summaries: new UsageSummaryPublisher({ publisher, ledger, clock }),
    mode: input.modeSource ?? fixedMode(input.mode ?? 'Enforce'),
    clock,
    onWouldDeny: (entry) => wouldDeny.push(entry),
  });
  return { quotas, store, ledger, publisher, wouldDeny };
}

/** Modo fijo de la política para las pruebas. */
export function fixedMode(mode: QuotaEnforcementMode): QuotaModeSource {
  return { current: async () => mode, currentFor: async () => mode };
}

function limitsOf(tenantId: string, limits: FakeQuotaLimits): TenantCommunicationLimitsSnapshot {
  return {
    tenantId,
    planCode: 'enterprise',
    maxMeetingParticipants: null,
    maxMeetingMinutes: null,
    maxConcurrentCalls: null,
    maxMonthlyMinutes: null,
    recordingEnabled: null,
    supportEnabled: true,
    isSuspended: false,
    enabledModules: [],
    maxRecordingMinutesMeeting: null,
    maxRecordingMinutesAudioCall: null,
    maxRecordingMinutesVideoCall: null,
    recordingVideoEnabled: null,
    transcriptEnabled: null,
    callsEnabled: null,
    maxCallMinutes: null,
    usagePeriodAnchorUtc: limits.usagePeriodAnchorUtc ?? null,
    recordingMinutesPerPeriod: limits.recordingMinutesPerPeriod ?? null,
    transcriptMinutesPerPeriod: limits.transcriptMinutesPerPeriod ?? null,
    maxConcurrentMeetings: limits.maxConcurrentMeetings ?? null,
    revisionNumber: null,
    updatedAtUtc: new Date(),
  };
}
