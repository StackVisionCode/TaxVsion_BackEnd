import Fastify, { type FastifyInstance, type FastifyReply, type FastifyRequest } from 'fastify';
import { readdirSync, readFileSync } from 'node:fs';
import { join } from 'node:path';
import { beforeAll, describe, expect, it, vi } from 'vitest';
import { randomUUID } from 'node:crypto';
import type { AppContainer } from '../../src/infrastructure/container.js';
import type { AuthenticatedPrincipal } from '../../src/infrastructure/jwks/jwt-verifier.js';

// Registra el código que exige cada ruta y corta ahí: el «pasa todo» de PlatformAdmin no deja verlo de otra forma.
const required = vi.hoisted(() => ({ last: null as string | null }));
vi.mock('../../src/api/http/require-platform-permission.js', () => ({
  requirePlatformPermission: vi.fn(async (_principal: unknown, code: string) => {
    required.last = code;
    return { status: 418, body: { code: 'Test.Stopped', message: 'stopped' } };
  }),
}));

const { registerQuotaPolicyRoutes } = await import('../../src/api/http/routes/quota-policy.route.js');
const { registerAdminSettingsRoutes } = await import('../../src/api/http/routes/admin-settings.route.js');
const { registerAdminAnalyticsRoutes } = await import('../../src/api/http/routes/admin-analytics.route.js');
const { registerAdminRecordingOperationsRoutes } = await import('../../src/api/http/routes/admin-recording-operations.route.js');

const ADMIN_PREFIX = '/communication/admin';
const GENERIC = 'communication.platform.manage';

// Rutas que siguen con el permiso genérico; las reemplazan lotes posteriores.
const FROZEN_GENERIC = [
  'GET /communication/admin/audit',
  'GET /communication/admin/platform-settings',
  'GET /communication/admin/recordings/:scope/:id',
  'PUT /communication/admin/platform-settings',
];

const principal: AuthenticatedPrincipal = {
  userId: randomUUID(),
  tenantId: randomUUID(),
  actorType: 'PlatformAdmin',
  permissions: [],
  permissionVersion: 1,
  sessionId: undefined,
  jti: undefined,
  raw: {},
};

const codes = new Map<string, string | null>();

async function buildApp(): Promise<{ app: FastifyInstance; routes: Array<{ method: string; url: string }> }> {
  const app = Fastify();
  const routes: Array<{ method: string; url: string }> = [];
  app.addHook('onRoute', (route) => {
    const methods = Array.isArray(route.method) ? route.method : [route.method];
    for (const method of methods) {
      if (method !== 'HEAD' && route.url.startsWith(ADMIN_PREFIX)) routes.push({ method, url: route.url });
    }
  });
  app.decorate('authenticate', async (request: FastifyRequest, _reply: FastifyReply) => {
    request.principal = principal;
  });
  const container = {} as unknown as AppContainer;
  await registerQuotaPolicyRoutes(app, container);
  await registerAdminSettingsRoutes(app, container);
  await registerAdminAnalyticsRoutes(app, container, {
    defaultRangeDays: 30,
    maxRangeDays: 90,
    tenantsMaxLimit: 100,
    grafanaUrl: null,
  });
  await registerAdminRecordingOperationsRoutes(app, container);
  await app.ready();
  return { app, routes };
}

function concreteUrl(url: string): string {
  return url.replace(':scope', 'Call').replace(':id', randomUUID()).replace(':tenantId', randomUUID());
}

function adminRoutesInSource(): number {
  const dir = join(process.cwd(), 'src', 'api', 'http', 'routes');
  const pattern = /app\.(get|post|put|patch|delete)\(\s*['"`]\/communication\/admin/g;
  return readdirSync(dir)
    .filter((file) => file.endsWith('.ts'))
    .reduce((total, file) => total + (readFileSync(join(dir, file), 'utf8').match(pattern)?.length ?? 0), 0);
}

describe('communication admin routes permissions', () => {
  beforeAll(async () => {
    const { app, routes } = await buildApp();
    for (const route of routes) {
      required.last = null;
      await app.inject({
        method: route.method as 'GET' | 'PUT' | 'POST',
        url: concreteUrl(route.url),
        ...(route.method === 'GET' ? {} : { payload: {} }),
      });
      codes.set(`${route.method} ${route.url}`, required.last);
    }
    await app.close();
  });

  it('every admin route in the source is registered and checked', () => {
    expect(codes.size).toBe(adminRoutesInSource());
  });

  it('every admin route requires a platform permission', () => {
    const offenders = [...codes].filter(
      ([, code]) =>
        code === null ||
        !(
          code.startsWith('platform.') ||
          code.startsWith('communication.platform.') ||
          code === 'communication.constraints.manage'
        ),
    );
    expect(offenders).toEqual([]);
  });

  it('only the frozen routes keep the generic permission', () => {
    const generic = [...codes]
      .filter(([, code]) => code === GENERIC)
      .map(([route]) => route)
      .sort();
    expect(generic).toEqual([...FROZEN_GENERIC].sort());
  });

  it('quota-policy GET and history require platform.config.read', () => {
    expect(codes.get('GET /communication/admin/quota-policy')).toBe('platform.config.read');
    expect(codes.get('GET /communication/admin/quota-policy/history')).toBe('platform.config.read');
  });

  it('quota-policy PUT requires platform.quota_policy.manage', () => {
    expect(codes.get('PUT /communication/admin/quota-policy')).toBe('platform.quota_policy.manage');
  });

  it('redeclare requires platform.operations.repair', () => {
    expect(codes.get('POST /communication/admin/files/redeclare-sources')).toBe('platform.operations.repair');
  });

  it('recompose requires platform.operations.repair', () => {
    expect(codes.get('POST /communication/admin/recordings/:scope/:id/recompose')).toBe('platform.operations.repair');
  });

  it('recording and transcript operations lists require platform.content.metadata.read', () => {
    const lists = [...codes].filter(([route]) => route.startsWith('GET /communication/admin/operations/'));
    expect(lists.map(([route]) => route).sort()).toEqual(
      [
        'GET /communication/admin/operations/recordings/bytes-by-tenant',
        'GET /communication/admin/operations/recordings/failed',
        'GET /communication/admin/operations/recordings/stuck',
        'GET /communication/admin/operations/recordings/unpurged-tracks',
        'GET /communication/admin/operations/transcripts/failed',
        'GET /communication/admin/operations/transcripts/queue',
      ].sort(),
    );
    expect(lists.every(([, code]) => code === 'platform.content.metadata.read')).toBe(true);
  });
});

// V2-F2-L12: toda escritura de plataforma (POST/PUT/PATCH/DELETE que llama requirePlatformPermission) registra al
// operador con operatorAudit.record, en el handler o en un ayudante del mismo archivo. Escaneo de fuentes.
// Escrituras sin registro hoy → lote que las cubre; sobra una entrada → rojo.
const AUDIT_KNOWN_DEBT: Record<string, string> = {};

// Quita comentarios y vacía cadenas (mismas posiciones) para buscar llamadas y paréntesis.
function maskSource(source: string): string {
  let out = '';
  let i = 0;
  while (i < source.length) {
    const c = source.charAt(i);
    const next = source[i + 1];
    if (c === '/' && next === '/') {
      while (i < source.length && source[i] !== '\n') out += source[i++] === '\n' ? '\n' : ' ';
    } else if (c === '/' && next === '*') {
      const end = source.indexOf('*/', i + 2);
      const stop = end < 0 ? source.length : end + 2;
      for (; i < stop; i++) out += source[i] === '\n' ? '\n' : ' ';
    } else if (c === "'" || c === '"' || c === '`') {
      out += c;
      i++;
      while (i < source.length && source[i] !== c) {
        if (source[i] === '\\') {
          out += '  ';
          i += 2;
          continue;
        }
        out += source[i] === '\n' ? '\n' : ' ';
        i++;
      }
      if (i < source.length) out += source[i++];
    } else {
      out += c;
      i++;
    }
  }
  return out;
}

// Desde el '(' en `open`, el texto hasta su paréntesis de cierre.
function balanced(masked: string, open: number): string {
  let depth = 0;
  for (let i = open; i < masked.length; i++) {
    if (masked[i] === '(') depth++;
    else if (masked[i] === ')' && --depth === 0) return masked.slice(open, i + 1);
  }
  return masked.slice(open);
}

// Ayudantes `const nombre = (async) (...) => {...}` o `function nombre(...) {...}` del archivo.
function helpers(masked: string): Map<string, string> {
  const found = new Map<string, string>();
  const declaration = /\b(?:const\s+(\w+)\s*=\s*(?:async\s*)?\(|(?:async\s+)?function\s+(\w+)\s*\()/g;
  for (const match of masked.matchAll(declaration)) {
    const name = match[1] ?? match[2] ?? '';
    const start = match.index + match[0].length - 1;
    const params = balanced(masked, start);
    const braceAt = masked.indexOf('{', start + params.length);
    let depth = 0;
    let end = braceAt;
    for (; end < masked.length; end++) {
      if (masked[end] === '{') depth++;
      else if (masked[end] === '}' && --depth === 0) break;
    }
    found.set(name, masked.slice(start, end + 1));
  }
  return found;
}

function recordsAudit(body: string, fileHelpers: Map<string, string>): boolean {
  const audit = /\boperatorAudit\s*\.\s*record\s*\(/;
  const seen = new Set<string>();
  const pending = [body];
  while (pending.length > 0) {
    const text = pending.pop() ?? '';
    if (audit.test(text)) return true;
    for (const [, name = ''] of text.matchAll(/\b(\w+)\s*\(/g)) {
      const helper = fileHelpers.get(name);
      if (helper && !seen.has(name)) {
        seen.add(name);
        pending.push(helper);
      }
    }
  }
  return false;
}

function platformWritesInSource(): Map<string, boolean> {
  const dir = join(process.cwd(), 'src', 'api', 'http', 'routes');
  const writes = new Map<string, boolean>();
  for (const file of readdirSync(dir).filter((f) => f.endsWith('.ts'))) {
    const source = readFileSync(join(dir, file), 'utf8');
    const masked = maskSource(source);
    const fileHelpers = helpers(masked);
    for (const match of masked.matchAll(/\bapp\.(post|put|patch|delete)\s*\(/g)) {
      const open = match.index + match[0].length - 1;
      const registration = balanced(masked, open);
      if (!/\brequirePlatformPermission\s*\(/.test(registration)) continue;
      const url = /['"`]([^'"`]*)['"`]/.exec(source.slice(open, open + registration.length))?.[1] ?? '?';
      const key = `${(match[1] ?? '').toUpperCase()} ${url}`;
      writes.set(key, recordsAudit(registration, fileHelpers));
    }
  }
  return writes;
}

describe('communication platform writes record operator audit', () => {
  it('every platform write records operator audit', () => {
    const writes = platformWritesInSource();
    const missing = [...writes].filter(([, audited]) => !audited).map(([route]) => route);
    const unexpected = missing.filter((route) => !(route in AUDIT_KNOWN_DEBT)).sort();
    const stale = Object.keys(AUDIT_KNOWN_DEBT)
      .filter((route) => !missing.includes(route))
      .sort();
    expect(writes.size).toBeGreaterThan(0);
    expect({ unexpected, stale }).toEqual({ unexpected: [], stale: [] });
  });
});
