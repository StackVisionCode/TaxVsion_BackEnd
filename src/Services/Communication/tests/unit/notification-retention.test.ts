import { describe, expect, it, vi } from 'vitest';
import { purgeNotificationEntries } from '../../src/infrastructure/schedulers/purge-scheduler.js';
import { defined } from '../helpers/defined.js';

describe('notification retention', () => {
  it('purges old read and unread rows in bounded batches', async () => {
    const findMany = vi
      .fn()
      .mockResolvedValueOnce([{ Id: 'n1' }, { Id: 'n2' }])
      .mockResolvedValueOnce([{ Id: 'n3' }]);
    const deleteMany = vi.fn().mockResolvedValueOnce({ count: 2 }).mockResolvedValueOnce({ count: 1 });
    const prisma = { notificationEntry: { findMany, deleteMany } } as never;
    const nowUtc = new Date('2026-10-18T12:00:00.000Z');

    const total = await purgeNotificationEntries(prisma, {
      nowUtc,
      readRetentionDays: 90,
      unreadRetentionDays: 180,
      batchSize: 2,
    });

    expect(total).toBe(3);
    expect(findMany).toHaveBeenCalledTimes(2);
    expect(defined(findMany.mock.calls[0])[0]).toMatchObject({
      where: {
        OR: [
          { ReadAtUtc: { not: null, lt: new Date('2026-07-20T12:00:00.000Z') } },
          { ReadAtUtc: null, CreatedAtUtc: { lt: new Date('2026-04-21T12:00:00.000Z') } },
          { ExpiresAtUtc: { lt: nowUtc } },
        ],
      },
      take: 2,
    });
    expect(deleteMany).toHaveBeenNthCalledWith(1, { where: { Id: { in: ['n1', 'n2'] } } });
    expect(deleteMany).toHaveBeenNthCalledWith(2, { where: { Id: { in: ['n3'] } } });
  });

  it('purges an expired campaign notice the same day it expires', async () => {
    const nowUtc = new Date('2026-12-29T12:00:00.000Z');
    const rows = [
      {
        Id: 'expired',
        ReadAtUtc: null,
        CreatedAtUtc: new Date('2026-12-20T12:00:00.000Z'),
        ExpiresAtUtc: new Date('2026-12-29T11:00:00.000Z'),
      },
      {
        Id: 'live',
        ReadAtUtc: null,
        CreatedAtUtc: new Date('2026-12-20T12:00:00.000Z'),
        ExpiresAtUtc: new Date('2026-12-30T11:00:00.000Z'),
      },
      {
        Id: 'forever',
        ReadAtUtc: null,
        CreatedAtUtc: new Date('2026-12-20T12:00:00.000Z'),
        ExpiresAtUtc: null,
      },
    ];
    type Cond = { ExpiresAtUtc?: { lt: Date }; ReadAtUtc?: unknown; CreatedAtUtc?: { lt: Date } };
    const hit = (row: (typeof rows)[number], cond: Cond) =>
      cond.ExpiresAtUtc
        ? row.ExpiresAtUtc !== null && row.ExpiresAtUtc < cond.ExpiresAtUtc.lt
        : cond.CreatedAtUtc !== undefined &&
          cond.ReadAtUtc === null &&
          row.CreatedAtUtc < cond.CreatedAtUtc.lt;
    const findMany = vi
      .fn()
      .mockImplementationOnce(async (args: { where: { OR: Cond[] } }) =>
        rows.filter((row) => args.where.OR.some((cond) => hit(row, cond))).map(({ Id }) => ({ Id })),
      )
      .mockResolvedValue([]);
    const deleteMany = vi.fn(async (args: { where: { Id: { in: string[] } } }) => ({
      count: args.where.Id.in.length,
    }));

    const total = await purgeNotificationEntries({ notificationEntry: { findMany, deleteMany } } as never, {
      nowUtc,
      readRetentionDays: 90,
      unreadRetentionDays: 180,
      batchSize: 100,
    });

    expect(total).toBe(1);
    expect(deleteMany).toHaveBeenCalledWith({ where: { Id: { in: ['expired'] } } });
  });
});
