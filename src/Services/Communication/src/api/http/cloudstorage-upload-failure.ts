import type { CloudStorageUploadError } from '../../infrastructure/cloudstorage/http-cloudstorage-upload-client.js';

/** Motivos de la oficina (cuota, suspensión) que un cliente o invitado nunca debe ver. */
const OFFICE_ONLY_CODES = new Set(['StorageQuota.Exceeded', 'StorageQuota.Suspended', 'StorageQuota.NotProvisioned']);

interface UploadFailure {
  readonly status: number;
  readonly body: { readonly code: string; readonly message: string };
}

/**
 * Respuesta a una subida que CloudStorage rechazó. Un 4xx (tipo, tamaño, cuota) se refleja; el resto es 502. Como
 * Communication llama con token de servicio, CloudStorage responde el motivo real: aquí se neutraliza para el cliente.
 */
export function cloudStorageUploadFailure(
  err: CloudStorageUploadError,
  actorType: string,
  fallbackCode: string,
  message: string = err.detail,
): UploadFailure {
  const isClient = actorType === 'CustomerPortal' || actorType === 'Guest';
  if (isClient && err.code !== null && OFFICE_ONLY_CODES.has(err.code)) {
    return {
      status: 409,
      body: {
        code: 'Storage.TemporarilyUnavailable',
        message: "This isn't available right now. Please contact your office.",
      },
    };
  }
  return {
    status: err.status >= 400 && err.status < 500 ? err.status : 502,
    body: { code: err.code ?? fallbackCode, message },
  };
}
