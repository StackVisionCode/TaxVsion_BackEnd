import { Prisma, type PrismaClient } from '@prisma/client';
import type {
  QuotaCounterRow,
  QuotaLedgerStore,
  QuotaReservationRow,
} from '../../application/ports/quota-ledger-store.js';
import type { QuotaReservationStatus } from '../../domain/usage/quota-usage.js';

type Db = PrismaClient | Prisma.TransactionClient;

/**
 * Libro sobre SQL Server. Las escrituras son sentencias directas y condicionales: el UPDATE de `addReserved` es lo
 * que impide que dos reservas por la última unidad pasen las dos; las inserciones usan HOLDLOCK para que la carrera
 * por la misma fila se resuelva sin error de clave duplicada.
 */
export class PrismaQuotaLedgerStore implements QuotaLedgerStore {
  constructor(
    private readonly db: Db,
    private readonly inTransaction = false,
  ) {}

  async transaction<T>(work: (store: QuotaLedgerStore) => Promise<T>): Promise<T> {
    if (this.inTransaction) return work(this);
    return (this.db as PrismaClient).$transaction((tx) => work(new PrismaQuotaLedgerStore(tx, true)), {
      maxWait: 10_000,
      timeout: 20_000,
    });
  }

  async findReservation(
    tenantId: string,
    key: string,
    operationId: string,
  ): Promise<QuotaReservationRow | null> {
    const row = await this.db.quotaReservation.findUnique({
      where: { TenantId_Key_OperationId: { TenantId: tenantId, Key: key, OperationId: operationId } },
    });
    return row ? reservationOf(row) : null;
  }

  async insertReservation(row: QuotaReservationRow): Promise<boolean> {
    // Un parámetro null llega como int y choca con datetime2: sin caducidad va el literal NULL.
    const expiresAtUtc = row.expiresAtUtc === null ? Prisma.sql`NULL` : Prisma.sql`${row.expiresAtUtc}`;
    const inserted = await this.db.$executeRaw`
      INSERT INTO [dbo].[QuotaReservations]
        ([TenantId], [Key], [OperationId], [PeriodKey], [Amount], [CommittedAmount], [Status], [ExpiresAtUtc], [CreatedAtUtc], [ClosedAtUtc])
      SELECT ${row.tenantId}, ${row.key}, ${row.operationId}, ${row.periodKey}, ${row.amount}, NULL, ${row.status},
        ${expiresAtUtc}, ${row.createdAtUtc}, NULL
      WHERE NOT EXISTS (
        SELECT 1 FROM [dbo].[QuotaReservations] WITH (UPDLOCK, HOLDLOCK)
        WHERE [TenantId] = ${row.tenantId} AND [Key] = ${row.key} AND [OperationId] = ${row.operationId});`;
    return inserted === 1;
  }

  async deleteReservation(
    tenantId: string,
    key: string,
    operationId: string,
    onlyReopenable: boolean,
  ): Promise<boolean> {
    const deleted = await this.db.quotaReservation.deleteMany({
      where: {
        TenantId: tenantId,
        Key: key,
        OperationId: operationId,
        ...(onlyReopenable ? { Status: { in: ['Released', 'Expired'] }, CommittedAmount: null } : {}),
      },
    });
    return deleted.count === 1;
  }

  async ensureCounter(tenantId: string, key: string, periodKey: string, nowUtc: Date): Promise<void> {
    await this.db.$executeRaw`
      MERGE [dbo].[QuotaCounters] WITH (HOLDLOCK) AS target
      USING (SELECT ${tenantId} AS TenantId, ${key} AS [Key], ${periodKey} AS PeriodKey) AS src
        ON target.[TenantId] = src.TenantId AND target.[Key] = src.[Key] AND target.[PeriodKey] = src.PeriodKey
      WHEN NOT MATCHED THEN INSERT ([TenantId], [Key], [PeriodKey], [Used], [Reserved], [Sequence], [UpdatedAtUtc])
        VALUES (src.TenantId, src.[Key], src.PeriodKey, 0, 0, 0, ${nowUtc});`;
  }

  async addReserved(
    tenantId: string,
    key: string,
    periodKey: string,
    amount: number,
    limit: number | null,
    nowUtc: Date,
  ): Promise<boolean> {
    const fits = limit === null ? Prisma.empty : Prisma.sql`AND [Used] + [Reserved] + ${amount} <= ${limit}`;
    const updated = await this.db.$executeRaw`
      UPDATE [dbo].[QuotaCounters]
      SET [Reserved] = [Reserved] + ${amount}, [Sequence] = [Sequence] + 1, [UpdatedAtUtc] = ${nowUtc}
      WHERE [TenantId] = ${tenantId} AND [Key] = ${key} AND [PeriodKey] = ${periodKey} ${fits};`;
    return updated === 1;
  }

  async closeReservation(
    tenantId: string,
    key: string,
    operationId: string,
    from: QuotaReservationStatus,
    to: QuotaReservationStatus,
    committedAmount: number | null | undefined,
    nowUtc: Date,
  ): Promise<boolean> {
    const committed =
      committedAmount === undefined
        ? Prisma.empty
        : committedAmount === null
          ? Prisma.sql`, [CommittedAmount] = NULL`
          : Prisma.sql`, [CommittedAmount] = ${committedAmount}`;
    const updated = await this.db.$executeRaw`
      UPDATE [dbo].[QuotaReservations]
      SET [Status] = ${to}, [ClosedAtUtc] = ${nowUtc} ${committed}
      WHERE [TenantId] = ${tenantId} AND [Key] = ${key} AND [OperationId] = ${operationId} AND [Status] = ${from};`;
    return updated === 1;
  }

  async settleReserved(
    tenantId: string,
    key: string,
    periodKey: string,
    reserved: number,
    usedIncrement: number,
    nowUtc: Date,
  ): Promise<void> {
    await this.db.$executeRaw`
      UPDATE [dbo].[QuotaCounters]
      SET [Reserved] = CASE WHEN [Reserved] >= ${reserved} THEN [Reserved] - ${reserved} ELSE 0 END,
        [Used] = [Used] + ${usedIncrement}, [Sequence] = [Sequence] + 1, [UpdatedAtUtc] = ${nowUtc}
      WHERE [TenantId] = ${tenantId} AND [Key] = ${key} AND [PeriodKey] = ${periodKey};`;
  }

  async returnUsed(
    tenantId: string,
    key: string,
    periodKey: string,
    amount: number,
    nowUtc: Date,
  ): Promise<void> {
    await this.db.$executeRaw`
      UPDATE [dbo].[QuotaCounters]
      SET [Used] = CASE WHEN [Used] >= ${amount} THEN [Used] - ${amount} ELSE 0 END,
        [Sequence] = [Sequence] + 1, [UpdatedAtUtc] = ${nowUtc}
      WHERE [TenantId] = ${tenantId} AND [Key] = ${key} AND [PeriodKey] = ${periodKey};`;
  }

  async findCounter(tenantId: string, key: string, periodKey: string): Promise<QuotaCounterRow | null> {
    const row = await this.db.quotaCounter.findUnique({
      where: { TenantId_Key_PeriodKey: { TenantId: tenantId, Key: key, PeriodKey: periodKey } },
    });
    return row ? counterOf(row) : null;
  }

  async listDueReservations(nowUtc: Date, batchSize: number): Promise<QuotaReservationRow[]> {
    const rows = await this.db.quotaReservation.findMany({
      where: { Status: 'Reserved', ExpiresAtUtc: { not: null, lte: nowUtc } },
      orderBy: { ExpiresAtUtc: 'asc' },
      take: batchSize,
    });
    return rows.map(reservationOf);
  }

  async listLiveCounters(sinceUtc: Date): Promise<QuotaCounterRow[]> {
    const rows = await this.db.quotaCounter.findMany({
      where: { OR: [{ PeriodKey: 'ongoing' }, { UpdatedAtUtc: { gte: sinceUtc } }] },
    });
    return rows.map(counterOf);
  }
}

function reservationOf(row: Prisma.QuotaReservationGetPayload<object>): QuotaReservationRow {
  return {
    tenantId: row.TenantId.toLowerCase(),
    key: row.Key,
    operationId: row.OperationId,
    periodKey: row.PeriodKey,
    amount: row.Amount,
    committedAmount: row.CommittedAmount,
    status: row.Status as QuotaReservationStatus,
    expiresAtUtc: row.ExpiresAtUtc,
    createdAtUtc: row.CreatedAtUtc,
    closedAtUtc: row.ClosedAtUtc,
  };
}

function counterOf(row: Prisma.QuotaCounterGetPayload<object>): QuotaCounterRow {
  return {
    tenantId: row.TenantId.toLowerCase(),
    key: row.Key,
    periodKey: row.PeriodKey,
    used: row.Used,
    reserved: row.Reserved,
    sequence: row.Sequence,
    updatedAtUtc: row.UpdatedAtUtc,
  };
}
