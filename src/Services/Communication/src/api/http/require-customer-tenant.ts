import { config } from '../../infrastructure/config.js';
import type { AppContainer } from '../../infrastructure/container.js';
import type { PlatformDenial } from './require-platform-permission.js';

// Mismo cuerpo para la oficina de plataforma y para una inexistente: no revela cuál existe.
const NOT_FOUND: PlatformDenial = {
  status: 404,
  body: { code: 'Tenant.NotFound', message: 'Tenant not found.' },
};

/**
 * Rutas de plataforma con `:tenantId` (equivalente a `[PlatformTenantRouteGuard]` en .NET): solo oficinas de
 * clientes que existen en la proyección local de oficinas. Se llama después del permiso.
 * Uso: `if (missing) return reply.code(missing.status).send(missing.body);`
 */
export async function requireCustomerTenant(
  tenantId: string,
  container: Pick<AppContainer, 'tenantTimeZones'>,
): Promise<PlatformDenial | null> {
  const id = tenantId.toLowerCase();
  if (id === config.platformTenantId) return NOT_FOUND;
  return (await container.tenantTimeZones.find(id)) ? null : NOT_FOUND;
}
