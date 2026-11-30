/**
 * Período de una cuota, igual que BuildingBlocks.Quotas.UsagePeriod (.NET). Mensual: empieza el día del ancla (inicio
 * del período de la suscripción) a medianoche de la oficina; día 29–31 → último día del mes corto; sin ancla, el mes
 * UTC. `key` es la fecha de inicio (`yyyy-MM-dd`). Concurrencia usa `ongoing`. Vectores comunes con .NET en
 * `deploy/tests/Shared/usage-period-vectors.json`.
 */
export class UsagePeriod {
  static readonly ongoingKey = 'ongoing';

  /** Sin período: lo que existe ahora (reuniones y llamadas abiertas). */
  static readonly ongoing = new UsagePeriod(UsagePeriod.ongoingKey, new Date(0), null);

  private constructor(
    readonly key: string,
    readonly startUtc: Date,
    /** Inicio del período siguiente (exclusivo); null en `ongoing`. */
    readonly endUtc: Date | null,
  ) {}

  /** Período mensual vigente en `nowUtc`. Una zona desconocida cuenta como UTC. */
  static monthOf(nowUtc: Date, anchorUtc: Date | null, timeZoneId: string | null): UsagePeriod {
    if (!anchorUtc) {
      const first = { year: nowUtc.getUTCFullYear(), month: nowUtc.getUTCMonth() + 1, day: 1 };
      return new UsagePeriod(format(first), toUtcMidnight(first), toUtcMidnight(addMonths(first, 1)));
    }
    const zone = resolveZone(timeZoneId);
    const anchorDay = civilDate(anchorUtc, zone).day;
    const today = civilDate(nowUtc, zone);
    let start = dayIn(today.year, today.month, anchorDay);
    if (compare(today, start) < 0) {
      const previous = addMonths(today, -1);
      start = dayIn(previous.year, previous.month, anchorDay);
    }
    const next = addMonths(start, 1);
    const end = dayIn(next.year, next.month, anchorDay);
    return new UsagePeriod(format(start), localMidnightUtc(start, zone), localMidnightUtc(end, zone));
  }

  /** Período de una clave guardada (reserva abierta). Si el ancla cambió y ya no casa, el fin queda abierto. */
  static ofKey(periodKey: string, anchorUtc: Date | null, timeZoneId: string | null): UsagePeriod {
    if (periodKey === UsagePeriod.ongoingKey) return UsagePeriod.ongoing;
    const date = parseDate(periodKey);
    if (!date) return new UsagePeriod(periodKey, new Date(0), null);
    const zone = anchorUtc ? resolveZone(timeZoneId) : 'UTC';
    const startUtc = localMidnightUtc(date, zone);
    const period = UsagePeriod.monthOf(new Date(startUtc.getTime() + 60_000), anchorUtc, timeZoneId);
    return period.key === periodKey ? period : new UsagePeriod(periodKey, startUtc, null);
  }

  contains(instantUtc: Date): boolean {
    return instantUtc >= this.startUtc && (this.endUtc === null || instantUtc < this.endUtc);
  }
}

interface CivilDay {
  readonly year: number;
  readonly month: number;
  readonly day: number;
}

function resolveZone(timeZoneId: string | null): string {
  if (!timeZoneId) return 'UTC';
  try {
    new Intl.DateTimeFormat('en-US', { timeZone: timeZoneId });
    return timeZoneId;
  } catch {
    return 'UTC';
  }
}

function civilDate(instant: Date, zone: string): CivilDay {
  const parts = new Intl.DateTimeFormat('en-CA', {
    timeZone: zone,
    year: 'numeric',
    month: '2-digit',
    day: '2-digit',
  }).formatToParts(instant);
  const part = (type: string): number => Number(parts.find((p) => p.type === type)?.value ?? 0);
  return { year: part('year'), month: part('month'), day: part('day') };
}

function offsetMinutes(instant: Date, zone: string): number {
  const name =
    new Intl.DateTimeFormat('en-US', { timeZone: zone, timeZoneName: 'longOffset' })
      .formatToParts(instant)
      .find((part) => part.type === 'timeZoneName')?.value ?? 'GMT';
  const match = /GMT([+-])(\d{1,2})(?::(\d{2}))?/.exec(name);
  if (!match) return 0;
  const minutes = Number(match[2]) * 60 + Number(match[3] ?? 0);
  return match[1] === '-' ? -minutes : minutes;
}

// Medianoche local como instante UTC; si no existe por el horario de verano, el primer instante del día.
function localMidnightUtc(date: CivilDay, zone: string): Date {
  const wallAsUtc = toUtcMidnight(date).getTime();
  const hour = 3_600_000;
  const before = offsetMinutes(new Date(wallAsUtc - 12 * hour), zone);
  const after = offsetMinutes(new Date(wallAsUtc + 12 * hour), zone);
  const valid = [...new Set([before, after])]
    .map((offset) => wallAsUtc - offset * 60_000)
    .filter((instant) => offsetMinutes(new Date(instant), zone) * 60_000 === wallAsUtc - instant)
    .sort((a, b) => a - b);
  return new Date(valid[0] ?? wallAsUtc - before * 60_000);
}

function toUtcMidnight(date: CivilDay): Date {
  return new Date(Date.UTC(date.year, date.month - 1, date.day));
}

function dayIn(year: number, month: number, day: number): CivilDay {
  return { year, month, day: Math.min(day, new Date(Date.UTC(year, month, 0)).getUTCDate()) };
}

function addMonths(date: CivilDay, months: number): CivilDay {
  const index = date.year * 12 + (date.month - 1) + months;
  return dayIn(Math.floor(index / 12), (index % 12) + 1, date.day);
}

function compare(a: CivilDay, b: CivilDay): number {
  return a.year - b.year || a.month - b.month || a.day - b.day;
}

function format(date: CivilDay): string {
  return `${date.year}-${String(date.month).padStart(2, '0')}-${String(date.day).padStart(2, '0')}`;
}

function parseDate(value: string): CivilDay | null {
  const match = /^(\d{4})-(\d{2})-(\d{2})$/.exec(value);
  return match ? { year: Number(match[1]), month: Number(match[2]), day: Number(match[3]) } : null;
}
