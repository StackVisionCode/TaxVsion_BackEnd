import type { PrismaClient } from '@prisma/client';
import { logger } from '../logger/logger.js';
import type { SettingsRepository } from '../../application/ports/settings-repository.js';
import type { EffectiveSettingsResolver } from '../../application/ports/effective-settings-resolver.js';
import type { RedisDistributedLock } from '../redis/redis-distributed-lock.js';
import type { AnalyticsRepository } from '../../application/ports/analytics-repository.js';
import { dayInTimeZone } from '../../application/services/analytics-recorder.js';
import { purgeCommunicationHistory } from './history-purge.js';
import type { FileDeletionRequester } from '../../application/ports/file-deletion-requester.js';
import { purgeExpiredTenantMessages } from '../../application/use-cases/chat-message-retention.js';
import { PrismaExpiredMessageStore } from '../persistence/prisma-expired-message-store.js';

/**
 * Purga datos viejos, dos categorias distintas:
 *   1. Datos de negocio (Message + MessageReceipt via cascade): SOLO para
 *      oficinas con la purga activa según su retención efectiva (global de la plataforma o la excepción
 *      por oficina que fija PlatformAdmin), usando sus días de retención de mensajes. Feature-flag OFF por
 *      default — un tenant admin lo prende explicitamente.
 *   2. Datos operativos (OutboxMessage ya publicado, ProcessedEvent inbox,
 *      IdempotencyRecord expirado): retencion global de PlatformCommunicationSettings
 *      (leida en cada tick), no depende de config de tenant — son solo
 *      housekeeping interno, no visibles al usuario final.
 *
 * Corre bajo `RedisDistributedLock` (un solo pod ejecuta por tick) — mismo
 * patron que outbox-drainer y missed-call-scheduler.
 *
 *   3. F10 (ADD-08 T-73): snapshot de analitica (`analyticsRetentionDays`) e historico de
 *      calls/meetings/invitaciones (`callsRetentionDays`/`meetingsRetentionDays`/
 *      `invitationsRetentionDays`, null = no se purga), ver history-purge.ts.
 *
 * Los archivos de los mensajes purgados se piden a CloudStorage antes de borrar (CP-15).
 */
const LOCK_KEY = 'comm:lock:purge-scheduler';

export interface PurgeSchedulerConfig {
  readonly intervalHours: number;
  readonly notificationReadRetentionDays: number;
  readonly notificationUnreadRetentionDays: number;
  readonly batchSize: number;
}

export function startPurgeScheduler(
  config: PurgeSchedulerConfig,
  deps: {
    prisma: PrismaClient;
    settings: SettingsRepository;
    lock: RedisDistributedLock;
    effectiveSettings: Pick<EffectiveSettingsResolver, 'platform' | 'resolve'>;
    analytics?: Pick<AnalyticsRepository, 'purgeBefore'>;
    /** F2-02 (CP-15): los archivos de los mensajes purgados van a la papelera de CloudStorage. */
    fileDeletion?: FileDeletionRequester;
  },
): { stop(): void } {
  const expiredMessages = new PrismaExpiredMessageStore(deps.prisma);
  const intervalMs = config.intervalHours * 3_600_000;

  const purge = async (): Promise<void> => {
    const now = new Date();
    const platform = await deps.effectiveSettings.platform();

    // Retención efectiva por oficina (global de la plataforma o la excepción que fijó PlatformAdmin).
    let purgedMessages = 0;
    let dryRunMessages = 0;
    let tenantsWithPurgeEnabled = 0;
    for (const tenantId of await deps.settings.listTenantsWithContent()) {
      const { retention } = await deps.effectiveSettings.resolve(tenantId);
      if (!retention.purgeEnabled) continue;
      tenantsWithPurgeEnabled += 1;
      const cutoff = new Date(now.getTime() - retention.messageDays * 86_400_000);
      const count = await purgeExpiredTenantMessages(tenantId, cutoff, {
        store: expiredMessages,
        fileDeletion: deps.fileDeletion,
        dryRun: retention.dryRun,
      });
      if (retention.dryRun) {
        // D-11: simulación; por oficina, lo que se borraría.
        dryRunMessages += count;
        if (count > 0) logger.info({ tenantId, messages: count, cutoff }, 'PurgeScheduler: dry run, messages not deleted');
      } else {
        purgedMessages += count;
      }
    }

    const outboxCutoff = new Date(now.getTime() - platform.outboxRetentionDays * 86_400_000);
    const outboxResult = await deps.prisma.outboxMessage.deleteMany({
      where: { PublishedAtUtc: { not: null, lt: outboxCutoff } },
    });

    const inboxCutoff = new Date(now.getTime() - platform.processedEventRetentionDays * 86_400_000);
    const inboxResult = await deps.prisma.processedEvent.deleteMany({
      where: { ProcessedAtUtc: { lt: inboxCutoff } },
    });

    const idempotencyCutoff = new Date(now.getTime() - platform.idempotencyRetentionDays * 86_400_000);
    const idempotencyResult = await deps.prisma.idempotencyRecord.deleteMany({
      where: { CreatedAtUtc: { lt: idempotencyCutoff } },
    });
    // F11 (E-259): subidas de adjuntos reservadas que nunca se enviaron (mismo plazo que la idempotencia).
    const reservationsResult = await deps.prisma.attachmentUploadReservation.deleteMany({
      where: { CreatedAtUtc: { lt: idempotencyCutoff } },
    });

    const purgedNotifications = await purgeNotificationEntries(deps.prisma, {
      nowUtc: now,
      readRetentionDays: config.notificationReadRetentionDays,
      unreadRetentionDays: config.notificationUnreadRetentionDays,
      batchSize: config.batchSize,
    });

    // F10: dia de corte en la zona de analitica (los dias del snapshot estan cortados en esa zona).
    const analyticsCutoffDay = dayInTimeZone(
      new Date(now.getTime() - platform.analyticsRetentionDays * 86_400_000).toISOString(),
      platform.analyticsTimeZone,
    );
    const purgedAnalyticsDays = deps.analytics ? await deps.analytics.purgeBefore(analyticsCutoffDay) : 0;
    const history = await purgeCommunicationHistory(deps.prisma, {
      now,
      retention: {
        callsRetentionDays: platform.callsRetentionDays,
        meetingsRetentionDays: platform.meetingsRetentionDays,
        invitationsRetentionDays: platform.invitationsRetentionDays,
      },
      batchSize: config.batchSize,
    });

    logger.info(
      {
        tenantsWithPurgeEnabled,
        purgedAnalyticsDays,
        purgedCalls: history.calls,
        purgedMeetings: history.meetings,
        purgedInvitations: history.invitations,
        purgedMessages,
        dryRunMessages,
        purgedOutboxMessages: outboxResult.count,
        purgedProcessedEvents: inboxResult.count,
        purgedIdempotencyRecords: idempotencyResult.count,
        purgedAttachmentReservations: reservationsResult.count,
        purgedNotifications,
      },
      'PurgeScheduler: tick complete',
    );
  };

  const tick = async (): Promise<void> => {
    try {
      const ran = await deps.lock.withLock(LOCK_KEY, Math.max(intervalMs * 2, 60_000), purge);
      if (ran === undefined) {
        logger.debug('PurgeScheduler: lock held by another pod, skipping tick');
      }
    } catch (err) {
      logger.error({ err: (err as Error).message }, 'PurgeScheduler tick failed');
    }
  };

  // Corre una vez al boot ademas del interval — a diferencia de los otros
  // schedulers, esperar `intervalHours` (tipicamente 24h) tras un deploy
  // fresco antes de la primera purga dejaria crecer las tablas operativas
  // sin necesidad.
  void tick();
  const handle = setInterval(() => void tick(), intervalMs);
  return {
    stop() {
      clearInterval(handle);
    },
  };
}

export async function purgeNotificationEntries(
  prisma: PrismaClient,
  input: {
    nowUtc: Date;
    readRetentionDays: number;
    unreadRetentionDays: number;
    batchSize: number;
  },
): Promise<number> {
  const readCutoff = new Date(input.nowUtc.getTime() - input.readRetentionDays * 86_400_000);
  const unreadCutoff = new Date(input.nowUtc.getTime() - input.unreadRetentionDays * 86_400_000);
  let total = 0;

  while (true) {
    const rows = await prisma.notificationEntry.findMany({
      where: {
        OR: [
          { ReadAtUtc: { not: null, lt: readCutoff } },
          { ReadAtUtc: null, CreatedAtUtc: { lt: unreadCutoff } },
          // Avisos caducados (campañas In-App): se borran sin esperar la retención.
          { ExpiresAtUtc: { lt: input.nowUtc } },
        ],
      },
      select: { Id: true },
      orderBy: { CreatedAtUtc: 'asc' },
      take: input.batchSize,
    });
    if (rows.length === 0) return total;

    const deleted = await prisma.notificationEntry.deleteMany({
      where: { Id: { in: rows.map((row) => row.Id) } },
    });
    total += deleted.count;
    if (rows.length < input.batchSize || deleted.count === 0) return total;
  }
}
