/**
 * V2-F5-L12 — acceso de solo exportacion del TenantAdmin de una oficina cerrada. Espejo de
 * `BuildingBlocks.ActorTypeAuthorization.ClosedTenantExportAccess` (.NET): Auth marca el token con
 * `tenant_access=export_only`; el Gateway y este servicio solo lo aceptan en las rutas del inventario.
 * Un token sin la marca no cambia en nada.
 */
export const CLOSED_TENANT_EXPORT_CLAIM = 'tenant_access';
export const EXPORT_ONLY = 'export_only';
export const TENANT_EXPORT_ONLY_CODE = 'Tenant.ExportOnly';
export const TENANT_EXPORT_ONLY_MESSAGE = 'This office is closed. Only data exports are available.';

/** Rutas de Communication del inventario (metodo y patron de Fastify). Lo compara una prueba con la lista .NET. */
export const CLOSED_TENANT_EXPORT_ROUTES: readonly (readonly [string, string])[] = [
  ['POST', '/communication/conversations/:id/attachments/:fileId/download-url'],
  // CP-08 (D-45): CSV con todo el chat de la oficina.
  ['POST', '/communication/exports/conversations'],
];

/** CP-03 (D-12): marca del token normal del TenantAdmin de una oficina bloqueada mientras corre su plazo de cierre. */
export const BLOCKED_OFFICE_CLAIM = 'office_export';
export const BLOCKED_OFFICE = 'blocked';

/** La marca de oficina bloqueada solo vale en el token de su TenantAdmin. */
export function isBlockedOfficeExportToken(
  payload: Readonly<Record<string, unknown>> | undefined,
  actorType: string | undefined,
): boolean {
  return payload?.[BLOCKED_OFFICE_CLAIM] === BLOCKED_OFFICE && actorType === 'TenantAdmin';
}

/** Liberacion de TaxOffix: sin ella el token de la oficina cerrada pide la exportacion, pero no descarga. */
export const EXPORT_RELEASE_CLAIM = 'export_release';
export const EXPORT_RELEASED = 'granted';
export const EXPORT_RELEASE_REQUIRED_CODE = 'Tenant.ExportReleaseRequired';
export const EXPORT_RELEASE_REQUIRED_MESSAGE =
  'Data exports open after TaxOffix releases them. Send a data export request first.';

export function isExportReleasedToken(payload: Readonly<Record<string, unknown>> | undefined): boolean {
  return payload?.[EXPORT_RELEASE_CLAIM] === EXPORT_RELEASED;
}

/** Espejo de `BlockedOfficeAccess` (.NET): TenantAdmin de una oficina bloqueada por no pagar. HTTP lo limita el Gateway. */
export const OFFICE_ACCESS_CLAIM = 'office_access';
export const BILLING_BLOCKED = 'billing_blocked';
export const BLOCKED_OFFICE_CODE = 'Auth.SubscriptionInactive';

export function isBillingBlockedToken(payload: Readonly<Record<string, unknown>> | undefined): boolean {
  return payload?.[OFFICE_ACCESS_CLAIM] === BILLING_BLOCKED;
}

export function isExportOnlyToken(payload: Readonly<Record<string, unknown>> | undefined): boolean {
  return payload?.[CLOSED_TENANT_EXPORT_CLAIM] === EXPORT_ONLY;
}

/** ¿Metodo y patron de ruta (`request.routeOptions.url`) estan en el inventario? */
export function isClosedTenantExportRoute(method: string, routeUrl: string | undefined): boolean {
  return CLOSED_TENANT_EXPORT_ROUTES.some(
    ([allowedMethod, path]) => allowedMethod === method.toUpperCase() && path === routeUrl,
  );
}
