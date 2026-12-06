import { randomUUID } from 'node:crypto';
import { isIPv4, isIPv6 } from 'node:net';
import {
  PlatformOperatorActionOutcomes,
  PlatformOperatorEventTypes,
  type PlatformOperatorActionOutcome,
  type PlatformOperatorActionRecordedEvent,
} from '../../contracts/events/platform-operator-events.js';
import { makeError, Result } from '../../domain/shared/result.js';
import { logger } from '../../infrastructure/logger/logger.js';
import type { IntegrationEventPublisher } from '../ports/integration-event-publisher.js';
import type { PlatformTenantProvider } from '../ports/platform-tenant-provider.js';

const SOURCE_SERVICE = 'Communication';

/** Quién hizo la acción: el usuario del JWT, su IP sin recortar y la traza de la petición. */
export interface PlatformOperator {
  readonly userId: string;
  readonly ip?: string | null | undefined;
  readonly correlationId?: string | undefined;
}

/** Lo que hizo el operador. `before` y `after` pasan por el guard de datos sensibles. */
export interface PlatformOperatorActionInput {
  readonly action: string;
  readonly resourceType: string;
  readonly resourceId: string;
  readonly targetTenantId?: string | null | undefined;
  readonly outcome?: PlatformOperatorActionOutcome | undefined;
  readonly reason?: string | null | undefined;
  readonly ticketId?: string | null | undefined;
  readonly before?: unknown;
  readonly after?: unknown;
  readonly isSensitiveRead?: boolean | undefined;
}

export interface PlatformOperatorAuditDeps {
  readonly publisher: Pick<IntegrationEventPublisher, 'enqueue'>;
  readonly platform: PlatformTenantProvider;
  /** `platformAudit.enabled` (PLATFORM_AUDIT_ENABLED). */
  readonly enabled: boolean;
}

/**
 * V2-F2-L11: espejo de BuildingBlocks PlatformOperatorAudit. Arma el registro y lo encola en el outbox justo después
 * de que la acción terminó bien. Nunca hace fallar la acción: una foto rechazada o un outbox caído solo se registran
 * en el log.
 */
export class PlatformOperatorAudit {
  constructor(private readonly deps: PlatformOperatorAuditDeps) {}

  /** null = no corresponde registrar (apagado) o la foto trae datos sensibles. */
  build(
    operator: PlatformOperator,
    input: PlatformOperatorActionInput,
    now: Date = new Date(),
  ): Result<PlatformOperatorActionRecordedEvent | null> {
    if (!this.deps.enabled) return Result.ok(null);
    const before = serializeAuditSnapshot(input.before);
    if (!before.isSuccess) return Result.fail(before.error);
    const after = serializeAuditSnapshot(input.after);
    if (!after.isSuccess) return Result.fail(after.error);

    const occurredOn = now.toISOString();
    return Result.ok({
      eventId: randomUUID(),
      eventType: PlatformOperatorEventTypes.ActionRecorded,
      tenantId: this.deps.platform.getPlatformTenantId(),
      correlationId: operator.correlationId,
      occurredOnUtc: occurredOn,
      occurredOn,
      operatorUserId: operator.userId,
      action: input.action,
      resourceType: input.resourceType,
      resourceId: input.resourceId,
      targetTenantId: input.targetTenantId ?? null,
      outcome: input.outcome ?? PlatformOperatorActionOutcomes.Succeeded,
      reason: platformReason(input.reason),
      ticketId: input.ticketId?.trim() || null,
      beforeJson: before.value,
      afterJson: after.value,
      isSensitiveRead: input.isSensitiveRead ?? false,
      ipMasked: maskOperatorIp(operator.ip),
      sourceService: SOURCE_SERVICE,
    });
  }

  async record(operator: PlatformOperator, input: PlatformOperatorActionInput): Promise<void> {
    const built = this.build(operator, input);
    if (!built.isSuccess) {
      logger.warn(
        { action: input.action, code: built.error.code },
        'platform operator audit snapshot rejected',
      );
      return;
    }
    if (!built.value) return;
    try {
      await this.deps.publisher.enqueue(built.value);
    } catch (err) {
      logger.error(
        { err: (err as Error).message, action: input.action, eventId: built.value.eventId },
        'platform operator audit could not be enqueued',
      );
    }
  }
}

// PlatformReason de .NET: de 10 a 500 caracteres sin espacios sobrantes; si no cumple, el motivo no viaja.
export const PLATFORM_REASON_MIN_LENGTH = 10;
export const PLATFORM_REASON_MAX_LENGTH = 500;

export function platformReason(raw: string | null | undefined): string | null {
  const trimmed = raw?.trim() ?? '';
  return trimmed.length < PLATFORM_REASON_MIN_LENGTH || trimmed.length > PLATFORM_REASON_MAX_LENGTH
    ? null
    : trimmed;
}

// AuditSnapshotGuard de .NET: sin identificadores fiscales, secretos ni cuentas, y sin textos largos.
export const AUDIT_SNAPSHOT_MAX_TEXT_LENGTH = 2000;
const EXACT_SENSITIVE_KEYS: ReadonlySet<string> = new Set(['ssn', 'itin', 'ein', 'efin']);
const CONTAINED_SENSITIVE_KEYS = [
  'taxidentifier',
  'password',
  'token',
  'secret',
  'accountnumber',
  'routingnumber',
] as const;

export const AuditSnapshotRejected = makeError(
  'Platform.AuditSnapshotRejected',
  'The audit snapshot contains sensitive keys or text that is too long.',
);

export function serializeAuditSnapshot(snapshot: unknown): Result<string | null> {
  if (snapshot === null || snapshot === undefined) return Result.ok(null);
  const json = JSON.stringify(snapshot) as string | undefined;
  if (json === undefined) return Result.ok(null);
  return isSafeNode(JSON.parse(json)) ? Result.ok(json) : Result.fail(AuditSnapshotRejected);
}

function isSafeNode(node: unknown): boolean {
  if (Array.isArray(node)) return node.every(isSafeNode);
  if (typeof node === 'string') return node.length <= AUDIT_SNAPSHOT_MAX_TEXT_LENGTH;
  if (node !== null && typeof node === 'object') {
    return Object.entries(node).every(([key, value]) => !isSensitiveKey(key) && isSafeNode(value));
  }
  return true;
}

function isSensitiveKey(key: string): boolean {
  // Códigos cortos solo exactos ("reinstated" contiene "ein"); palabras largas basta con que aparezcan.
  const normalized = key.replace(/[_-]/g, '').toLowerCase();
  return (
    EXACT_SENSITIVE_KEYS.has(normalized) || CONTAINED_SENSITIVE_KEYS.some((word) => normalized.includes(word))
  );
}

// OperatorIpMask de .NET: /24 en IPv4 y /48 en IPv6; una IPv4 mapeada a IPv6 se trata como IPv4.
export function maskOperatorIp(raw: string | null | undefined): string | null {
  const zoneAt = raw?.indexOf('%') ?? -1;
  const ip = (zoneAt >= 0 ? raw?.slice(0, zoneAt) : raw)?.trim() ?? '';
  if (isIPv4(ip)) return maskIPv4(ip.split('.').map(Number));
  if (!isIPv6(ip)) return null;

  const groups = ipv6Groups(ip);
  if (groups.slice(0, 5).every((g) => g === 0) && groups[5] === 0xffff) {
    const [high = 0, low = 0] = groups.slice(6);
    return maskIPv4([high >> 8, high & 0xff, low >> 8, low & 0xff]);
  }
  return `${formatIPv6([...groups.slice(0, 3), 0, 0, 0, 0, 0])}/48`;
}

function maskIPv4(octets: readonly number[]): string {
  return `${octets[0]}.${octets[1]}.${octets[2]}.0/24`;
}

/** Los 8 grupos de 16 bits de una IPv6 ya validada (admite `::` y una IPv4 al final). */
function ipv6Groups(ip: string): number[] {
  let text = ip;
  const tail = /(\d{1,3})\.(\d{1,3})\.(\d{1,3})\.(\d{1,3})$/.exec(text);
  if (tail) {
    const [a, b, c, d] = tail.slice(1).map(Number) as [number, number, number, number];
    text = `${text.slice(0, tail.index)}${((a << 8) | b).toString(16)}:${((c << 8) | d).toString(16)}`;
  }
  const parse = (part: string) => (part ? part.split(':').map((h) => parseInt(h, 16)) : []);
  const [head = '', rest] = text.split('::');
  if (rest === undefined) return parse(head);
  const left = parse(head);
  const right = parse(rest);
  return [...left, ...Array<number>(8 - left.length - right.length).fill(0), ...right];
}

/** Forma corta de RFC 5952 (la que imprime .NET): la tira de ceros más larga, de 2 o más, va como `::`. */
function formatIPv6(groups: readonly number[]): string {
  let bestStart = -1;
  let bestLength = 0;
  for (let i = 0; i < groups.length; ) {
    if (groups[i] !== 0) {
      i += 1;
      continue;
    }
    let end = i;
    while (end < groups.length && groups[end] === 0) end += 1;
    if (end - i > bestLength) {
      bestStart = i;
      bestLength = end - i;
    }
    i = end;
  }
  const hex = groups.map((g) => g.toString(16));
  if (bestLength < 2) return hex.join(':');
  return `${hex.slice(0, bestStart).join(':')}::${hex.slice(bestStart + bestLength).join(':')}`;
}
