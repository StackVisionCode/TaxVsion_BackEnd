import { makeError, type DomainError } from '../shared/result.js';
import type { QuotaReservationStatus } from './quota-usage.js';

/** Errores de uso del libro, con los códigos de BuildingBlocks.Quotas. Agotarse no es un error del libro. */
export const QuotaErrorCodes = {
  InvalidRequest: 'Quota.InvalidRequest',
  OperationMismatch: 'Quota.OperationMismatch',
  ReservationNotFound: 'Quota.ReservationNotFound',
  ReservationNotOpen: 'Quota.ReservationNotOpen',
  CommitExceedsReservation: 'Quota.CommitExceedsReservation',
} as const;

export const QuotaErrors = {
  invalidRequest(field: string): DomainError {
    return makeError(QuotaErrorCodes.InvalidRequest, 'The quota request is not valid.', { field });
  },
  operationMismatch(key: string, operationId: string): DomainError {
    return makeError(
      QuotaErrorCodes.OperationMismatch,
      'This operation was already reserved with a different amount or period.',
      { key, operationId },
    );
  },
  reservationNotFound(key: string, operationId: string): DomainError {
    return makeError(QuotaErrorCodes.ReservationNotFound, 'No reservation exists for this operation.', {
      key,
      operationId,
    });
  },
  reservationNotOpen(key: string, operationId: string, status: QuotaReservationStatus): DomainError {
    return makeError(
      QuotaErrorCodes.ReservationNotOpen,
      'The reservation is no longer open for this action.',
      {
        key,
        operationId,
        status,
      },
    );
  },
  commitExceedsReservation(key: string, reserved: number, actual: number): DomainError {
    return makeError(
      QuotaErrorCodes.CommitExceedsReservation,
      'The committed amount must be between zero and the reserved amount.',
      { key, reserved, actual },
    );
  },
};
