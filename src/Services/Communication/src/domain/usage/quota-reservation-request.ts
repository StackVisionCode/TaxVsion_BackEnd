import { Result } from '../shared/result.js';
import { QuotaErrors } from './quota-errors.js';
import type { QuotaReservationMode } from './quota-enforcement-mode.js';

const keyMaxLength = 100;
const periodKeyMaxLength = 32;
const operationIdMaxLength = 128;

/**
 * Pedido de reserva (mismo contrato que BuildingBlocks.Quotas). `operationId` es el id natural de la operación
 * (grabación, reunión, llamada), sin datos personales. `limit` null = ilimitado (se cuenta igual). `expiresAtUtc`
 * deja que el barrido la libere si la operación nunca se cierra.
 */
export class QuotaReservationRequest {
  private constructor(
    readonly tenantId: string,
    readonly key: string,
    readonly periodKey: string,
    readonly amount: number,
    readonly operationId: string,
    readonly limit: number | null,
    readonly mode: QuotaReservationMode,
    readonly expiresAtUtc: Date | null,
  ) {}

  static create(input: {
    tenantId: string;
    key: string;
    periodKey: string;
    amount: number;
    operationId: string;
    limit: number | null;
    mode?: QuotaReservationMode;
    expiresAtUtc?: Date | null;
  }): Result<QuotaReservationRequest> {
    const invalid = invalidField(input);
    if (invalid) return Result.fail(QuotaErrors.invalidRequest(invalid));
    return Result.ok(
      new QuotaReservationRequest(
        input.tenantId,
        input.key.trim(),
        input.periodKey.trim(),
        input.amount,
        input.operationId.trim(),
        input.limit,
        input.mode ?? 'Enforce',
        input.expiresAtUtc ?? null,
      ),
    );
  }
}

function invalidField(input: {
  tenantId: string;
  key: string;
  periodKey: string;
  amount: number;
  operationId: string;
  limit: number | null;
}): string | null {
  if (!input.tenantId?.trim()) return 'tenantId';
  if (!fits(input.key, keyMaxLength)) return 'key';
  if (!fits(input.periodKey, periodKeyMaxLength)) return 'periodKey';
  if (!fits(input.operationId, operationIdMaxLength)) return 'operationId';
  if (!Number.isInteger(input.amount) || input.amount <= 0) return 'amount';
  if (input.limit !== null && (!Number.isInteger(input.limit) || input.limit < 0)) return 'limit';
  return null;
}

function fits(value: string | null | undefined, maxLength: number): boolean {
  return !!value && value.trim().length > 0 && value.trim().length <= maxLength;
}
