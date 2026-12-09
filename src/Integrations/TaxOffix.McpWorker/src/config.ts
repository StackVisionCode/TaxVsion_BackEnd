import type { OAuthHelpers } from '@cloudflare/workers-oauth-provider';

export const PROFILE_SCOPE = 'taxoffix:profile:read';
export const CLIENTS_SCOPE = 'taxoffix:clients:read';
export const SCOPES = [PROFILE_SCOPE, CLIENTS_SCOPE];

export interface Env {
  ENABLED: string;
  MCP_ORIGIN: string;
  // Request-scoped office binding, derived from consent / encrypted grant, never a global tenant.
  OFFICE_ORIGIN: string;
  JWT_ISSUER: string;
  JWT_AUDIENCE: string;
  OAUTH_KV: KVNamespace;
  OAUTH_PROVIDER: OAuthHelpers;
  MCP_LIMITER: RateLimit;
  // Solo si una política Access requiere credenciales de servicio. No eluden JWT ni RBAC.
  CF_ACCESS_CLIENT_ID?: string;
  CF_ACCESS_CLIENT_SECRET?: string;
}

export interface GrantProps {
  userId: string;
  tenantId: string;
  officeOrigin: string;
  accessToken: string;
  expiresAt: number;
  scopes: string[];
}

/** Only TaxOffix office origins. Tool arguments can never choose this binding. */
export function officeOrigin(env: Pick<Env, 'OFFICE_ORIGIN'>): string {
  const u = new URL(env.OFFICE_ORIGIN);
  if (u.origin !== env.OFFICE_ORIGIN || u.protocol !== 'https:' || !/^[a-z0-9](?:[a-z0-9-]{0,61}[a-z0-9])?\.taxoffix\.io$/.test(u.hostname)) {
    throw new Error('Invalid configured office origin');
  }
  if (['app', 'api', 'mcp', 'www', 'portal', 'auth', 'admin', 'mail', 'smtp', 'autodiscover'].includes(u.hostname.split('.')[0])) throw new Error('An office host is required');
  return u.origin;
}

export function officeFromSlug(slug: string): string {
  if (!/^[a-z0-9](?:[a-z0-9-]{0,61}[a-z0-9])?$/.test(slug)) throw new Error('Invalid office subdomain');
  return officeOrigin({ OFFICE_ORIGIN: `https://${slug}.taxoffix.io` });
}

export function scopedOffice(env: Env, origin: string): Env {
  return { ...env, OFFICE_ORIGIN: officeOrigin({ OFFICE_ORIGIN: origin }) };
}

export function mcpOrigin(env: Pick<Env, 'MCP_ORIGIN'>): string {
  const u = new URL(env.MCP_ORIGIN);
  if (u.origin !== env.MCP_ORIGIN || u.protocol !== 'https:' || u.hostname !== 'mcp.taxoffix.io') {
    throw new Error('Invalid configured MCP origin');
  }
  return u.origin;
}

export function tokenLifetime(props: Pick<GrantProps, 'expiresAt'>, now = Date.now()): number {
  const seconds = Math.floor(props.expiresAt - now / 1000) - 5;
  // KV necesita TTL >=60; no se extiende un token del CRM para satisfacer ese mínimo.
  if (!Number.isSafeInteger(props.expiresAt) || seconds < 60) throw new Error('CRM session must be renewed');
  return Math.min(seconds, 900);
}
