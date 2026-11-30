import { readFileSync } from 'node:fs';
import { fileURLToPath } from 'node:url';
import { describe, expect, it } from 'vitest';
import { UsagePeriod } from '../../src/domain/usage/usage-period.js';

// Vectores comunes con .NET (BuildingBlocks.Quotas.UsagePeriod): mismos datos, misma clave de período.
interface PeriodVector {
  readonly nowUtc: string;
  readonly anchorUtc: string | null;
  readonly zone: string;
  readonly key: string;
  readonly startUtc: string;
  readonly endUtc: string;
  readonly note: string;
}

const vectorsPath = fileURLToPath(
  new URL('../../../../../deploy/tests/Shared/usage-period-vectors.json', import.meta.url),
);
const vectors = (JSON.parse(readFileSync(vectorsPath, 'utf-8')) as { periods: PeriodVector[] }).periods;

describe('UsagePeriod', () => {
  it.each(vectors)('$note', (vector) => {
    const period = UsagePeriod.monthOf(
      new Date(vector.nowUtc),
      vector.anchorUtc ? new Date(vector.anchorUtc) : null,
      vector.zone,
    );

    expect(period.key).toBe(vector.key);
    expect(period.startUtc.toISOString()).toBe(new Date(vector.startUtc).toISOString());
    expect(period.endUtc?.toISOString()).toBe(new Date(vector.endUtc).toISOString());
  });

  it('an unknown zone counts as UTC', () => {
    const period = UsagePeriod.monthOf(
      new Date('2026-06-10T12:00:00Z'),
      new Date('2026-05-10T00:00:00Z'),
      'Not/AZone',
    );

    expect(period.key).toBe('2026-06-10');
    expect(period.startUtc.toISOString()).toBe('2026-06-10T00:00:00.000Z');
  });

  it('ongoing has no end and contains any instant after the epoch', () => {
    expect(UsagePeriod.ongoing.key).toBe('ongoing');
    expect(UsagePeriod.ongoing.endUtc).toBeNull();
    expect(UsagePeriod.ongoing.contains(new Date('2030-01-01T00:00:00Z'))).toBe(true);
  });

  it('rebuilds a monthly period from its key with the same anchor and zone', () => {
    const anchor = new Date('2026-03-15T14:00:00Z');
    const period = UsagePeriod.ofKey('2026-10-15', anchor, 'America/New_York');

    expect(period.key).toBe('2026-10-15');
    expect(period.startUtc.toISOString()).toBe('2026-10-15T04:00:00.000Z');
    expect(period.endUtc?.toISOString()).toBe('2026-11-15T05:00:00.000Z');
    expect(UsagePeriod.ofKey('ongoing', anchor, 'UTC')).toBe(UsagePeriod.ongoing);
  });
});
