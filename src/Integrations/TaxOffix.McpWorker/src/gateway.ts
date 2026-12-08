import { createLocalJWKSet, jwtVerify, type JWTPayload } from 'jose';
import { z } from 'zod';
import { officeOrigin, type Env, type GrantProps } from './config.ts';

export class GatewayError extends Error {
  readonly status: number;
  readonly code: string;
  constructor(status: number, code: string) { super(code); this.status = status; this.code = code; }
}

export type Fetcher = (request: Request) => Promise<Response>;
const MAX_RESPONSE_BYTES = 512 * 1024;
const guid = z.guid();
const meSchema = z.object({
  id: guid, name: z.string(), lastName: z.string(), actorType: z.enum(['TenantAdmin', 'TenantEmployee']),
  tenant: z.object({ id: guid, name: z.string(), subDomain: z.string() }),
  exportAccess: z.unknown().nullish(), isBreakGlass: z.boolean().optional(),
});

export function serviceHeaders(env: Env): Headers {
  const h = new Headers({ Accept: 'application/json', 'Cache-Control': 'no-store' });
  if (env.CF_ACCESS_CLIENT_ID && env.CF_ACCESS_CLIENT_SECRET) {
    h.set('CF-Access-Client-Id', env.CF_ACCESS_CLIENT_ID);
    h.set('CF-Access-Client-Secret', env.CF_ACCESS_CLIENT_SECRET);
  }
  return h;
}

/** Lectura acotada para no almacenar páginas HTML de Access ni errores que contengan PII. */
export async function boundedJson(response: Response): Promise<unknown> {
  if (!response.ok) {
    await response.body?.cancel();
    throw new GatewayError(response.status, response.status === 401 ? 'session_expired' : response.status === 403 ? 'access_denied' : 'gateway_unavailable');
  }
  if (!response.headers.get('content-type')?.includes('application/json')) {
    await response.body?.cancel();
    throw new GatewayError(502, 'gateway_not_json');
  }
  const reader = response.body?.getReader();
  if (!reader) throw new GatewayError(502, 'empty_gateway_response');
  const chunks: Uint8Array[] = [];
  let length = 0;
  while (true) {
    const part = await reader.read();
    if (part.done) break;
    length += part.value.byteLength;
    if (length > MAX_RESPONSE_BYTES) {
      await reader.cancel();
      throw new GatewayError(502, 'gateway_response_too_large');
    }
    chunks.push(part.value);
  }
  const bytes = new Uint8Array(length);
  let offset = 0;
  for (const chunk of chunks) { bytes.set(chunk, offset); offset += chunk.byteLength; }
  try { return JSON.parse(new TextDecoder().decode(bytes)); }
  catch { throw new GatewayError(502, 'invalid_gateway_response'); }
}

/** Único inventario saliente. No hay proxy genérico, URL, método ni cabeceras elegibles por la IA. */
export async function gatewayCall(
  env: Env, token: string, operation: 'me' | 'clients', body?: unknown, fetcher: Fetcher = fetch,
): Promise<unknown> {
  const base = officeOrigin(env);
  const path = operation === 'me' ? '/auth/me' : '/customers/search';
  const headers = serviceHeaders(env);
  headers.set('Authorization', `Bearer ${token}`);
  if (operation === 'clients') headers.set('Content-Type', 'application/json');
  const response = await fetcher(new Request(base + path, {
    method: operation === 'me' ? 'GET' : 'POST', headers,
    body: operation === 'clients' ? JSON.stringify(body) : undefined,
    redirect: 'manual', signal: AbortSignal.timeout(10000),
  }));
  // Nunca se reenvía el bearer al destino de una redirección.
  return boundedJson(response);
}

export function validateClaims(payload: JWTPayload): { userId: string; tenantId: string; expiresAt: number } {
  const userId = guid.parse(payload.sub);
  const tenantId = guid.parse(payload.tenant_id);
  if (typeof payload.exp !== 'number' || payload.exp <= Date.now() / 1000) throw new GatewayError(401, 'session_expired');
  if (!['TenantAdmin', 'TenantEmployee'].includes(String(payload.actor_type)) || payload.surface ||
    (payload.session_surface && payload.session_surface !== 'workspace') ||
    payload.mfa_enroll || payload.pwd_change || payload.op_attest || payload.tenant_access) {
    throw new GatewayError(403, 'workspace_session_required');
  }
  return { userId, tenantId, expiresAt: payload.exp };
}

/** Valida firma/audiencia y después consulta Auth: el JWT no basta si el usuario o sesión se revocaron. */
export async function authenticateCrm(env: Env, token: string, fetcher: Fetcher = fetch): Promise<Omit<GrantProps, 'scopes'>> {
  if (!token || token.length > 20000 || !/^[A-Za-z0-9_-]+\.[A-Za-z0-9_-]+\.[A-Za-z0-9_-]+$/.test(token)) {
    throw new GatewayError(401, 'invalid_crm_token');
  }
  const base = officeOrigin(env);
  const response = await fetcher(new Request(base + '/auth/.well-known/jwks.json', {
    headers: serviceHeaders(env), redirect: 'manual', signal: AbortSignal.timeout(10000),
  }));
  const jwks = z.object({ keys: z.array(z.object({ kty: z.string() }).passthrough()).max(20) }).parse(await boundedJson(response));
  let payload: JWTPayload;
  try {
    ({ payload } = await jwtVerify(token, createLocalJWKSet(jwks), {
      algorithms: ['RS256'], issuer: env.JWT_ISSUER, audience: env.JWT_AUDIENCE,
      requiredClaims: ['sub', 'tenant_id', 'exp', 'sid', 'actor_type'], clockTolerance: 0,
    }));
  } catch { throw new GatewayError(401, 'invalid_crm_token'); }
  const identity = validateClaims(payload);
  const me = meSchema.parse(await gatewayCall(env, token, 'me', undefined, fetcher));
  if (me.id !== identity.userId || me.tenant.id !== identity.tenantId ||
    me.tenant.subDomain.toLowerCase() !== new URL(base).hostname.split('.')[0] || me.exportAccess || me.isBreakGlass) {
    throw new GatewayError(403, 'office_mismatch');
  }
  return { ...identity, officeOrigin: base, accessToken: token };
}

export async function currentProfile(env: Env, props: GrantProps, fetcher: Fetcher = fetch) {
  assertGrantOffice(env, props);
  const me = meSchema.parse(await gatewayCall(env, props.accessToken, 'me', undefined, fetcher));
  if (me.id !== props.userId || me.tenant.id !== props.tenantId || me.tenant.subDomain.toLowerCase() !== new URL(props.officeOrigin).hostname.split('.')[0] || me.exportAccess || me.isBreakGlass) {
    throw new GatewayError(403, 'office_mismatch');
  }
  // Sin email, teléfono, permisos administrativos ni otros datos del perfil.
  return { id: me.id, name: me.name, lastName: me.lastName, office: me.tenant.name, officeId: me.tenant.id };
}

export function assertGrantOffice(env: Env, props: GrantProps) {
  if (props.officeOrigin !== officeOrigin(env)) throw new GatewayError(403, 'office_mismatch');
  if (props.expiresAt <= Date.now() / 1000) throw new GatewayError(401, 'session_expired');
}

export const searchSchema = z.object({
  term: z.string().trim().min(2).max(100).optional(),
  page: z.number().int().min(1).max(1000).default(1),
  size: z.number().int().min(1).max(50).default(20),
}).strict();

const customerSchema = z.object({
  id: guid, displayName: z.string(), kind: z.union([z.string(), z.number()]), status: z.union([z.string(), z.number()]),
});

export async function searchClients(env: Env, props: GrantProps, input: unknown, fetcher: Fetcher = fetch) {
  assertGrantOffice(env, props);
  const args = searchSchema.parse(input);
  // Una búsqueda POST es de solo lectura y evita que el término quede en los logs de URL.
  const result = z.object({ items: z.array(customerSchema).max(50), page: z.number(), size: z.number(), totalCount: z.number(), hasMore: z.boolean() })
    .parse(await gatewayCall(env, props.accessToken, 'clients', { ...args, status: 'Active', sort: 'Name', dir: 'Asc' }, fetcher));
  return result;
}
