import { Result, type DomainError } from '../../domain/shared/result.js';
import { QUOTA_TECHNICAL_MAX } from '../../domain/settings/technical-limits.js';
import {
  CommunicationQuotaErrors,
  CommunicationQuotaKeys,
  minutesOf,
  type CommunicationQuotaKey,
} from '../../domain/usage/communication-quota.js';
import { QuotaErrorCodes } from '../../domain/usage/quota-errors.js';
import type { QuotaReservationMode } from '../../domain/usage/quota-enforcement-mode.js';
import { QuotaReservationRequest } from '../../domain/usage/quota-reservation-request.js';
import { consumedOf, remainingOf, type QuotaUsage } from '../../domain/usage/quota-usage.js';
import { UsagePeriod } from '../../domain/usage/usage-period.js';
import { logger } from '../../infrastructure/logger/logger.js';
import type { LimitsRepository } from '../ports/settings-repository.js';
import type { TenantTimeZoneStore } from '../ports/tenant-time-zone-store.js';
import type { QuotaModeSource } from './cached-quota-mode-reader.js';
import type { QuotaLedger } from './quota-ledger.js';
import type { UsageSummaryPublisher } from './usage-summary-publisher.js';

/** Registro de «habría denegado» en Measure: oficina, clave, límite y consumo; sin datos personales. */
export interface QuotaWouldDeny {
  readonly tenantId: string;
  readonly key: CommunicationQuotaKey;
  readonly limit: number;
  readonly used: number;
}

/** Consumo de una cuota para los ajustes del CRM. */
export interface CommunicationQuotaUsage {
  readonly key: CommunicationQuotaKey;
  readonly limit: number | null;
  readonly used: number;
  readonly remaining: number | null;
  readonly resetsAtUtc: string | null;
}

export interface CommunicationQuotasDeps {
  readonly ledger: QuotaLedger;
  readonly limits: Pick<LimitsRepository, 'findByTenantId'>;
  readonly timeZones: Pick<TenantTimeZoneStore, 'find'>;
  readonly summaries?: UsageSummaryPublisher | undefined;
  /** Interruptor de la política (se lee en cada operación); las claves de llamadas ya se cumplían y siguen en Enforce. */
  readonly mode: QuotaModeSource;
  readonly clock?: (() => Date) | undefined;
  readonly onWouldDeny?: ((entry: QuotaWouldDeny) => void) | undefined;
}

interface ReserveInput {
  readonly tenantId: string;
  readonly key: CommunicationQuotaKey;
  readonly period: UsagePeriod;
  readonly amount: number;
  readonly operationId: string;
  readonly limit: number | null;
  readonly mode: QuotaReservationMode;
  readonly expiresAtUtc: Date;
  readonly denied: (data: { limit: number; used: number; resetsAtUtc: Date | null }) => DomainError;
}

const MINUTE_MS = 60_000;
/** Margen de caducidad sobre la duración máxima: una operación que nunca se cierra libera su reserva. */
const EXPIRY_MARGIN_MS = 15 * MINUTE_MS;
/** Un transcript encolado que nunca vuelve libera sus minutos al día siguiente. */
const TRANSCRIPT_EXPIRY_MS = 24 * 60 * MINUTE_MS;
/** Ventana de la republicación diaria: contadores mensuales tocados en el último período largo. */
const LIVE_COUNTER_WINDOW_MS = 35 * 24 * 60 * MINUTE_MS;

/**
 * Reglas de cuándo Communication reserva, confirma y libera en su libro (COM-009, PB-07). Reserva al empezar
 * (grabación: el tope por grabación; llamada: su duración máxima; reunión y llamada: un hueco), confirma lo real al
 * cerrar y libera lo que no se usó. Lo ya autorizado nunca se corta. Con `Off` no llama al libro.
 */
export class CommunicationQuotas {
  private lastRepublishDay: string | null = null;

  constructor(private readonly deps: CommunicationQuotasDeps) {}

  /** Con `Off`, las llamadas vuelven al conteo anterior (rollback). */
  async isEnabled(): Promise<boolean> {
    return (await this.deps.mode.current()) !== 'Off';
  }

  async currentPeriod(tenantId: string): Promise<UsagePeriod> {
    const [limits, zone] = await this.tenantContext(tenantId);
    return UsagePeriod.monthOf(this.now(), limits?.usagePeriodAnchorUtc ?? null, zone);
  }

  async reserveRecording(input: {
    tenantId: string;
    sessionId: string;
    capMinutes: number;
  }): Promise<Result<void>> {
    const mode = await this.deps.mode.currentFor(CommunicationQuotaKeys.RecordingMinutes);
    if (mode === 'Off') return Result.okVoid();
    const limits = await this.deps.limits.findByTenantId(input.tenantId);
    return this.reserve({
      tenantId: input.tenantId,
      key: CommunicationQuotaKeys.RecordingMinutes,
      period: await this.currentPeriod(input.tenantId),
      amount: Math.max(1, input.capMinutes),
      operationId: input.sessionId,
      limit: capped(limits?.recordingMinutesPerPeriod, QUOTA_TECHNICAL_MAX.recordingMinutesPerPeriod),
      mode,
      expiresAtUtc: this.after(input.capMinutes * MINUTE_MS + EXPIRY_MARGIN_MS),
      denied: (data) => CommunicationQuotaErrors.recordingMinutesExceeded(data),
    });
  }

  /** Al cerrar la grabación: confirma los minutos grabados y libera el resto del tope. */
  async settleRecording(input: {
    tenantId: string;
    sessionId: string;
    recordedSeconds: number;
  }): Promise<void> {
    await this.commitMinutes(
      input.tenantId,
      CommunicationQuotaKeys.RecordingMinutes,
      input.sessionId,
      minutesOf(input.recordedSeconds),
    );
  }

  /** Grabación fallida: libera lo reservado o devuelve lo ya confirmado. */
  async releaseRecording(input: { tenantId: string; sessionId: string }): Promise<void> {
    await this.giveBack(input.tenantId, CommunicationQuotaKeys.RecordingMinutes, input.sessionId);
  }

  async reserveTranscript(input: {
    tenantId: string;
    operationId: string;
    seconds: number;
  }): Promise<Result<void>> {
    const mode = await this.deps.mode.currentFor(CommunicationQuotaKeys.TranscriptMinutes);
    if (mode === 'Off') return Result.okVoid();
    const limits = await this.deps.limits.findByTenantId(input.tenantId);
    return this.reserve({
      tenantId: input.tenantId,
      key: CommunicationQuotaKeys.TranscriptMinutes,
      period: await this.currentPeriod(input.tenantId),
      amount: Math.max(1, minutesOf(input.seconds)),
      operationId: input.operationId,
      limit: capped(limits?.transcriptMinutesPerPeriod, QUOTA_TECHNICAL_MAX.transcriptMinutesPerPeriod),
      mode,
      expiresAtUtc: this.after(TRANSCRIPT_EXPIRY_MS),
      denied: (data) => CommunicationQuotaErrors.transcriptMinutesExceeded(data),
    });
  }

  async commitTranscript(input: { tenantId: string; operationId: string }): Promise<void> {
    await this.commitMinutes(
      input.tenantId,
      CommunicationQuotaKeys.TranscriptMinutes,
      input.operationId,
      null,
    );
  }

  /** Transcript fallido: libera si no se había confirmado (lo ya transcrito no se devuelve). */
  async releaseTranscript(input: { tenantId: string; operationId: string }): Promise<void> {
    await this.releaseOpen(input.tenantId, CommunicationQuotaKeys.TranscriptMinutes, input.operationId);
  }

  async reserveMeeting(input: {
    tenantId: string;
    meetingId: string;
    maxDurationMinutes: number;
  }): Promise<Result<void>> {
    const mode = await this.deps.mode.currentFor(CommunicationQuotaKeys.ConcurrentMeetings);
    if (mode === 'Off') return Result.okVoid();
    const limits = await this.deps.limits.findByTenantId(input.tenantId);
    return this.reserve({
      tenantId: input.tenantId,
      key: CommunicationQuotaKeys.ConcurrentMeetings,
      period: UsagePeriod.ongoing,
      amount: 1,
      operationId: input.meetingId,
      limit: capped(limits?.maxConcurrentMeetings, QUOTA_TECHNICAL_MAX.maxConcurrentMeetings),
      mode,
      expiresAtUtc: this.after(input.maxDurationMinutes * MINUTE_MS + EXPIRY_MARGIN_MS),
      denied: (data) => CommunicationQuotaErrors.meetingsExceeded(data),
    });
  }

  async releaseMeeting(input: { tenantId: string; meetingId: string }): Promise<void> {
    await this.releaseOpen(input.tenantId, CommunicationQuotaKeys.ConcurrentMeetings, input.meetingId);
  }

  /**
   * PB-07: un hueco de llamada simultánea por reserva (no por COUNT) y la duración máxima de la llamada en los
   * minutos del mes. Estos límites ya se cumplían: con el libro encendido van siempre en Enforce. Los minutos del
   * mes son solo de video: una llamada de audio reserva solo su hueco.
   */
  async reserveCall(input: {
    tenantId: string;
    callId: string;
    video: boolean;
    maxConcurrentCalls: number | null;
    maxMonthlyMinutes: number | null;
    maxCallMinutes: number | null;
    ringingTimeoutSeconds: number;
  }): Promise<Result<void>> {
    if (!(await this.isEnabled())) return Result.okVoid();
    const callMinutes = input.maxCallMinutes ?? QUOTA_TECHNICAL_MAX.callMinutes;
    const expiresAtUtc = this.after(
      input.ringingTimeoutSeconds * 1000 + callMinutes * MINUTE_MS + EXPIRY_MARGIN_MS,
    );
    const slot = await this.reserve({
      tenantId: input.tenantId,
      key: CommunicationQuotaKeys.ConcurrentCalls,
      period: UsagePeriod.ongoing,
      amount: 1,
      operationId: input.callId,
      limit: input.maxConcurrentCalls,
      mode: 'Enforce',
      expiresAtUtc,
      denied: (data) =>
        CommunicationQuotaErrors.callLimitReached('concurrent', { ...data, resetsAtUtc: null }),
    });
    if (!slot.isSuccess || !input.video) return slot;
    const minutes = await this.reserveVideoMinutes({
      tenantId: input.tenantId,
      callId: input.callId,
      minutes: callMinutes,
      maxMonthlyMinutes: input.maxMonthlyMinutes,
      expiresAtUtc,
    });
    if (!minutes.isSuccess)
      await this.releaseOpen(input.tenantId, CommunicationQuotaKeys.ConcurrentCalls, input.callId);
    return minutes;
  }

  /** Al encender la cámara en una llamada de audio: reserva los minutos de video que le quedan a la llamada. */
  async reserveUpgradeToVideo(input: {
    tenantId: string;
    callId: string;
    minutes: number;
    maxMonthlyMinutes: number | null;
  }): Promise<Result<void>> {
    if (!(await this.isEnabled())) return Result.okVoid();
    return this.reserveVideoMinutes({
      ...input,
      expiresAtUtc: this.after(input.minutes * MINUTE_MS + EXPIRY_MARGIN_MS),
    });
  }

  private async reserveVideoMinutes(input: {
    tenantId: string;
    callId: string;
    minutes: number;
    maxMonthlyMinutes: number | null;
    expiresAtUtc: Date;
  }): Promise<Result<void>> {
    return this.reserve({
      tenantId: input.tenantId,
      key: CommunicationQuotaKeys.CallMinutes,
      period: await this.currentPeriod(input.tenantId),
      amount: Math.max(1, input.minutes),
      operationId: input.callId,
      limit: input.maxMonthlyMinutes,
      mode: 'Enforce',
      expiresAtUtc: input.expiresAtUtc,
      denied: (data) => CommunicationQuotaErrors.callLimitReached('monthly', data),
    });
  }

  /** Fin de la llamada por cualquier camino: libera el hueco y confirma los minutos de video (0 = libera). */
  async settleCall(input: { tenantId: string; callId: string; videoSeconds: number }): Promise<void> {
    if (!(await this.isEnabled())) return;
    await this.releaseOpen(input.tenantId, CommunicationQuotaKeys.ConcurrentCalls, input.callId);
    const minutes = minutesOf(input.videoSeconds);
    if (minutes === 0)
      await this.releaseOpen(input.tenantId, CommunicationQuotaKeys.CallMinutes, input.callId);
    else await this.commitMinutes(input.tenantId, CommunicationQuotaKeys.CallMinutes, input.callId, minutes);
  }

  /** Consumo de cada cuota para los ajustes del CRM. Los límites de llamadas vienen de la configuración efectiva. */
  async usageOverview(
    tenantId: string,
    calls: { maxConcurrentCalls: number | null; maxMonthlyMinutes: number | null },
  ): Promise<CommunicationQuotaUsage[]> {
    if (!(await this.isEnabled())) return [];
    const limits = await this.deps.limits.findByTenantId(tenantId);
    const month = await this.currentPeriod(tenantId);
    const rows: Array<[CommunicationQuotaKey, UsagePeriod, number | null]> = [
      [
        CommunicationQuotaKeys.RecordingMinutes,
        month,
        capped(limits?.recordingMinutesPerPeriod, QUOTA_TECHNICAL_MAX.recordingMinutesPerPeriod),
      ],
      [
        CommunicationQuotaKeys.TranscriptMinutes,
        month,
        capped(limits?.transcriptMinutesPerPeriod, QUOTA_TECHNICAL_MAX.transcriptMinutesPerPeriod),
      ],
      [CommunicationQuotaKeys.CallMinutes, month, calls.maxMonthlyMinutes],
      [
        CommunicationQuotaKeys.ConcurrentMeetings,
        UsagePeriod.ongoing,
        capped(limits?.maxConcurrentMeetings, QUOTA_TECHNICAL_MAX.maxConcurrentMeetings),
      ],
      [CommunicationQuotaKeys.ConcurrentCalls, UsagePeriod.ongoing, calls.maxConcurrentCalls],
    ];
    return Promise.all(
      rows.map(async ([key, period, limit]) => {
        const usage = await this.deps.ledger.getUsage(tenantId, key, period.key);
        return {
          key,
          limit,
          used: consumedOf(usage),
          remaining: remainingOf(usage, limit),
          resetsAtUtc: period.endUtc?.toISOString() ?? null,
        };
      }),
    );
  }

  /** Dentro del barrido existente: caduca reservas, publica lo retenido y republica una vez al día. */
  async maintain(now: Date): Promise<{ expired: number; republished: number }> {
    if (!(await this.isEnabled())) return { expired: 0, republished: 0 };
    const expired = await this.deps.ledger.expire(now);
    for (const usage of expired) await this.summarize(usage, consumedOf(usage), null);
    await this.deps.summaries?.flushPending();
    return { expired: expired.length, republished: await this.republishDaily(now) };
  }

  private async republishDaily(now: Date): Promise<number> {
    const day = now.toISOString().slice(0, 10);
    if (!this.deps.summaries || this.lastRepublishDay === day) return 0;
    this.lastRepublishDay = day;
    let published = 0;
    for (const counter of await this.deps.ledger.listLiveCounters(
      new Date(now.getTime() - LIVE_COUNTER_WINDOW_MS),
    )) {
      const period =
        counter.periodKey === UsagePeriod.ongoingKey
          ? UsagePeriod.ongoing
          : await this.currentPeriod(counter.tenantId);
      if (period.key !== counter.periodKey) continue;
      await this.deps.summaries.publish(counter.tenantId, period, {
        ...counter,
        updatedAtUtc: counter.updatedAtUtc,
      });
      published += 1;
    }
    return published;
  }

  private async reserve(input: ReserveInput): Promise<Result<void>> {
    const request = QuotaReservationRequest.create({ ...input, periodKey: input.period.key });
    if (!request.isSuccess) {
      logger.warn(
        { err: request.error, tenantId: input.tenantId, key: input.key },
        'quota request is not valid',
      );
      return Result.okVoid();
    }
    const outcome = await this.deps.ledger.tryReserve(request.value);
    if (!outcome.isSuccess) {
      logger.warn(
        { err: outcome.error, tenantId: input.tenantId, key: input.key },
        'quota reservation rejected',
      );
      return Result.okVoid();
    }
    const { usage, isAllowed, limitExceeded, decision } = outcome.value;
    if (!isAllowed) {
      return Result.fail(
        input.denied({ limit: input.limit ?? 0, used: consumedOf(usage), resetsAtUtc: input.period.endUtc }),
      );
    }
    if (decision !== 'Reserved') return Result.okVoid();
    const before = consumedOf(usage) - input.amount;
    if (limitExceeded && input.limit !== null) {
      this.deps.onWouldDeny?.({ tenantId: input.tenantId, key: input.key, limit: input.limit, used: before });
    }
    await this.summarize(usage, before, input.limit);
    return Result.okVoid();
  }

  private async commitMinutes(
    tenantId: string,
    key: CommunicationQuotaKey,
    operationId: string,
    minutes: number | null,
  ): Promise<void> {
    if (!(await this.isEnabled())) return;
    await this.safely(tenantId, key, async () => {
      let result = await this.deps.ledger.commit(tenantId, key, operationId, minutes ?? undefined);
      // Lo real pasó del tope reservado (margen del corte): se confirma el tope.
      if (!result.isSuccess && result.error.code === QuotaErrorCodes.CommitExceedsReservation) {
        result = await this.deps.ledger.commit(
          tenantId,
          key,
          operationId,
          Number(result.error.params?.['reserved']),
        );
      }
      if (result.isSuccess) await this.summarize(result.value, consumedOf(result.value), null);
    });
  }

  private async releaseOpen(
    tenantId: string,
    key: CommunicationQuotaKey,
    operationId: string,
  ): Promise<void> {
    if (!(await this.isEnabled())) return;
    await this.safely(tenantId, key, async () => {
      const result = await this.deps.ledger.release(tenantId, key, operationId);
      if (result.isSuccess) await this.summarize(result.value, consumedOf(result.value), null);
    });
  }

  private async giveBack(tenantId: string, key: CommunicationQuotaKey, operationId: string): Promise<void> {
    if (!(await this.isEnabled())) return;
    await this.safely(tenantId, key, async () => {
      let result = await this.deps.ledger.release(tenantId, key, operationId);
      if (!result.isSuccess && result.error.params?.['status'] === 'Committed') {
        result = await this.deps.ledger.releaseUnit(tenantId, key, operationId);
      }
      if (result.isSuccess) await this.summarize(result.value, consumedOf(result.value), null);
    });
  }

  // Cerrar una operación nunca falla por el libro: sin reserva (operación anterior al despliegue) no hay nada que hacer.
  private async safely(tenantId: string, key: string, work: () => Promise<void>): Promise<void> {
    try {
      await work();
    } catch (err) {
      logger.warn({ err, tenantId, key }, 'quota settlement failed');
    }
  }

  private async summarize(usage: QuotaUsage, consumedBefore: number, limit: number | null): Promise<void> {
    if (!this.deps.summaries) return;
    try {
      const [limits, zone] = await this.tenantContext(usage.tenantId);
      const period = UsagePeriod.ofKey(usage.periodKey, limits?.usagePeriodAnchorUtc ?? null, zone);
      await this.deps.summaries.changed({ tenantId: usage.tenantId, period, usage, consumedBefore, limit });
    } catch (err) {
      logger.warn({ err, tenantId: usage.tenantId, key: usage.key }, 'usage summary not published');
    }
  }

  private tenantContext(tenantId: string) {
    return Promise.all([
      this.deps.limits.findByTenantId(tenantId),
      this.deps.timeZones.find(tenantId).then((zone) => zone?.timeZoneId ?? null),
    ]);
  }

  private now(): Date {
    return this.deps.clock?.() ?? new Date();
  }

  private after(ms: number): Date {
    return new Date(this.now().getTime() + ms);
  }
}

/** Un valor del plan por encima del máximo técnico se recorta (Subscription ya lo valida). */
function capped(value: number | null | undefined, max: number): number | null {
  return value === null || value === undefined ? null : Math.min(Math.max(0, value), max);
}
