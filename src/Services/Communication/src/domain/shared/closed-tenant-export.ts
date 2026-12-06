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
];

export function isExportOnlyToken(payload: Readonly<Record<string, unknown>> | undefined): boolean {
  return payload?.[CLOSED_TENANT_EXPORT_CLAIM] === EXPORT_ONLY;
}

/** ¿Metodo y patron de ruta (`request.routeOptions.url`) estan en el inventario? */
export function isClosedTenantExportRoute(method: string, routeUrl: string | undefined): boolean {
  return CLOSED_TENANT_EXPORT_ROUTES.some(
    ([allowedMethod, path]) => allowedMethod === method.toUpperCase() && path === routeUrl,
  );
}
