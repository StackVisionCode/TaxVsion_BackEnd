import type { OfficeStorageSpace, StorageSpaceReader } from '../../application/ports/storage-space-reader.js';
import type { ServiceTokenClient } from '../auth/service-token-client.js';
import { config } from '../config.js';
import { logger } from '../logger/logger.js';

// Quien pide grabar espera esta respuesta.
const TIMEOUT_MS = 3000;

/** GET {cloudStorageBaseUrl}/internal/storage/usage con el token M2M de la oficina. */
export class HttpStorageSpaceReader implements StorageSpaceReader {
  constructor(private readonly tokens: Pick<ServiceTokenClient, 'getToken'>) {}

  async read(tenantId: string): Promise<OfficeStorageSpace | null> {
    try {
      const token = await this.tokens.getToken(tenantId);
      const response = await fetch(`${config.cloudStorage.baseUrl}/internal/storage/usage`, {
        headers: { authorization: `Bearer ${token}` },
        signal: AbortSignal.timeout(TIMEOUT_MS),
      });
      if (!response.ok) {
        logger.warn({ status: response.status, tenantId }, 'cloudstorage usage request failed');
        return null;
      }
      const body = (await response.json()) as { availableBytes?: unknown; isSuspended?: unknown; isProvisioned?: unknown };
      if (body.isProvisioned !== true || typeof body.availableBytes !== 'number') return null;
      return { availableBytes: body.availableBytes, isSuspended: body.isSuspended === true };
    } catch (err) {
      logger.warn({ err, tenantId }, 'cloudstorage usage request failed');
      return null;
    }
  }
}
