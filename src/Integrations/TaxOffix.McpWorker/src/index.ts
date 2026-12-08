import OAuthProvider, { AuthorizationError, OAuthError, insufficientScope, type OAuthResourceContext } from '@cloudflare/workers-oauth-provider';
import { z } from 'zod';
import { CLIENTS_SCOPE, PROFILE_SCOPE, SCOPES, mcpOrigin, officeOrigin, officeFromSlug, scopedOffice, tokenLifetime, type Env, type GrantProps } from './config.ts';
import { authenticateCrm, assertGrantOffice, GatewayError } from './gateway.ts';
import { consentPage } from './consent.ts';
import { handleMcp } from './mcp.ts';

const result = (status: number, error: string) => Response.json({ error }, { status, headers: { 'Cache-Control': 'no-store' } });

async function smallBody(request: Request): Promise<string> {
  const reader = request.body?.getReader();
  if (!reader) throw new GatewayError(400, 'body_required');
  let length = 0; let body = ''; const decoder = new TextDecoder();
  while (true) {
    const part = await reader.read();
    if (part.done) break;
    length += part.value.byteLength;
    if (length > 32768) { await reader.cancel(); throw new GatewayError(413, 'request_too_large'); }
    body += decoder.decode(part.value, { stream: true });
  }
  return body + decoder.decode();
}

const interactive = {
  async fetch(request: Request, env: Env): Promise<Response> {
    const url = new URL(request.url);
    const oauth = env.OAUTH_PROVIDER;
    if (url.pathname === '/authorize' && request.method === 'GET') {
      const auth = await oauth.parseAuthRequest(request);
      // PKCE obligatorio también para clientes confidenciales.
      if (!auth.codeChallenge || auth.codeChallengeMethod !== 'S256') return result(400, 'pkce_s256_required');
      if (!auth.scope.length || auth.scope.some(scope => !SCOPES.includes(scope))) return result(400, 'invalid_scope');
      const details = await oauth.describeConsent(auth);
      const consent = await oauth.beginConsent(auth);
      consent.headers.set('Content-Type', 'text/html; charset=utf-8');
      const callbackOrigin = new URL(auth.redirectUri).origin;
      consent.headers.set('Content-Security-Policy', `default-src 'none'; style-src 'unsafe-inline'; form-action 'self' https://*.taxoffix.io ${callbackOrigin === 'null' ? '' : callbackOrigin}; frame-ancestors 'none'; base-uri 'none'`);
      return new Response(consentPage(details, consent.handle, url.searchParams.get('office') ?? ''), { headers: consent.headers });
    }
    if (url.pathname === '/authorize' && request.method === 'POST') {
      if (request.headers.get('Origin') !== mcpOrigin(env)) return result(403, 'origin_not_allowed');
      if (!request.headers.get('content-type')?.startsWith('application/x-www-form-urlencoded')) return result(415, 'form_required');
      const form = new URLSearchParams(await smallBody(request));
      const handle = form.get('handle') ?? '';
      if (form.get('decision') !== 'approve') {
        const denied = await oauth.denyConsent(request, handle);
        return new Response(null, { status: 303, headers: denied.headers });
      }
      const scopes = form.getAll('scope');
      if (!scopes.length || scopes.some(scope => !SCOPES.includes(scope))) return result(400, 'invalid_scope');
      let selectedOffice: string;
      try { selectedOffice = officeFromSlug(form.get('office') ?? ''); }
      catch { return result(400, 'invalid_office'); }
      const approved = await oauth.approveConsent(request, handle, { scope: scopes });
      const upstream = await oauth.beginUpstream(approved.request, {
        data: { officeOrigin: selectedOffice }, headers: approved.headers,
      });
      const connect = new URL('/mcp-connect.html', selectedOffice);
      connect.hash = new URLSearchParams({ state: upstream.state }).toString();
      upstream.headers.set('Location', connect.href);
      upstream.headers.set('Referrer-Policy', 'no-referrer');
      return new Response(null, { status: 303, headers: upstream.headers });
    }
    if (url.pathname === '/connect/complete' && request.method === 'OPTIONS') {
      let scoped: Env;
      try { scoped = scopedOffice(env, request.headers.get('Origin') ?? ''); }
      catch { return result(403, 'origin_not_allowed'); }
      return cors(new Response(null, { status: 204 }), scoped);
    }
    if (url.pathname === '/connect/complete' && request.method === 'POST') {
      let scoped: Env;
      try { scoped = scopedOffice(env, request.headers.get('Origin') ?? ''); }
      catch { return result(403, 'origin_not_allowed'); }
      try {
        if (!request.headers.get('content-type')?.startsWith('application/json')) return cors(result(415, 'json_required'), scoped);
        const body = z.object({ state: z.string().regex(/^[A-Za-z0-9_-]{43}$/), accessToken: z.string().max(20000) }).strict()
          .parse(JSON.parse(await smallBody(request)));
        // El helper valida la cookie HttpOnly del navegador y consume el estado de un solo uso.
        const callback = new URL('/connect/complete', mcpOrigin(env));
        callback.searchParams.set('state', body.state);
        const upstream = await oauth.finishUpstream<{ officeOrigin: string }>(new Request(callback, { headers: request.headers }));
        if (upstream.data.officeOrigin !== officeOrigin(scoped)) return cors(result(403, 'office_mismatch'), scoped);
        const identity = await authenticateCrm(scoped, body.accessToken);
        tokenLifetime(identity);
        const scopes = upstream.request.scope.filter(s => SCOPES.includes(s));
        if (!scopes.length) return cors(result(403, 'invalid_scope'), scoped);
        const props: GrantProps = { ...identity, scopes };
        const completed = await oauth.completeAuthorization({
          request: upstream.request, userId: `${identity.tenantId}_${identity.userId}`,
          scope: scopes, metadata: { office: new URL(identity.officeOrigin).hostname }, props,
          revokeExistingGrants: false,
        });
        upstream.headers.set('Content-Type', 'application/json');
        return cors(new Response(JSON.stringify({ redirectTo: completed.redirectTo }), { headers: upstream.headers }), scoped);
      } catch (error) {
        return cors(result(error instanceof GatewayError ? error.status : 400,
          error instanceof GatewayError ? error.code : 'connection_failed_restart_authorization'), scoped);
      }
    }
    if (url.pathname === '/health' && request.method === 'GET') return Response.json({ service: 'taxoffix-mcp', mode: 'read-only', tenancy: 'per-user-per-office' });
    return result(404, 'not_found');
  },
};

function cors(response: Response, env: Env) {
  const headers = new Headers(response.headers);
  headers.set('Access-Control-Allow-Origin', officeOrigin(env));
  headers.set('Access-Control-Allow-Credentials', 'true');
  headers.set('Access-Control-Allow-Methods', 'POST, OPTIONS');
  headers.set('Access-Control-Allow-Headers', 'Content-Type');
  headers.set('Vary', 'Origin');
  headers.set('Cache-Control', 'no-store');
  return new Response(response.body, { status: response.status, headers });
}

function provider(env: Env) {
  const origin = mcpOrigin(env);
  return new OAuthProvider<Env>({
    apiRoute: '/mcp', authorizeEndpoint: '/authorize', tokenEndpoint: '/token',
    clientRegistrationEndpoint: '/register', defaultHandler: interactive,
    scopesSupported: SCOPES, requiredScopes: [PROFILE_SCOPE],
    accessTokenTTL: 300, refreshTokenTTL: 0, clientRegistrationTTL: 86400,
    allowTokenExchangeGrant: false, clientIdMetadataDocumentEnabled: true,
    resourceMetadata: { resource: origin + '/mcp', resource_name: 'TaxOffix' },
    tokenExchangeCallback: async options => {
      const props = options.props as GrantProps;
      try {
        assertGrantOffice(scopedOffice(env, props.officeOrigin), props);
        return { accessTokenTTL: tokenLifetime(props), refreshTokenTTL: 0 };
      } catch { throw new OAuthError('invalid_grant', { description: 'Reconnect TaxOffix to renew the office authorization.' }); }
    },
    apiHandler: {
      async fetch(request: Request, env: Env, context: ExecutionContext) {
        const ctx = context as OAuthResourceContext<GrantProps>;
        const original = ctx.props;
        if (!original || !Array.isArray(original.scopes)) return result(401, 'invalid_grant');
        // La reducción de scopes de OAuth manda sobre los props originales de la concesión.
        const scopes = original.scopes.filter(s => ctx.auth.scope.includes(s) && SCOPES.includes(s));
        if (!scopes.includes(PROFILE_SCOPE)) return insufficientScope(ctx.auth, [PROFILE_SCOPE]);
        const props: GrantProps = { ...original, scopes };
        try { assertGrantOffice(scopedOffice(env, props.officeOrigin), props); }
        catch { return result(401, 'office_authorization_expired'); }
        const limit = await env.MCP_LIMITER.limit({ key: `user:${props.tenantId}:${props.userId}` });
        if (!limit.success) return result(429, 'rate_limited');
        return handleMcp(request, scopedOffice(env, props.officeOrigin), props);
      },
    },
  });
}

export default {
  async fetch(request: Request, env: Env, ctx: ExecutionContext): Promise<Response> {
    if (env.ENABLED !== 'true') return result(503, 'mcp_not_enabled');
    try {
      if (new URL(request.url).origin !== mcpOrigin(env)) return result(404, 'not_found');
      // Límite también para DCR y flujos de autorización públicos.
      const limit = await env.MCP_LIMITER.limit({ key: `ip:${request.headers.get('CF-Connecting-IP') ?? 'unknown'}` });
      if (!limit.success) return result(429, 'rate_limited');
      if (new URL(request.url).pathname === '/mcp' && request.headers.has('Origin')) {
        const origins = [mcpOrigin(env), 'https://chatgpt.com', 'https://claude.ai', 'https://vscode.dev', 'https://insiders.vscode.dev'];
        if (!origins.includes(request.headers.get('Origin')!)) return result(403, 'origin_not_allowed');
      }
      // Some clients start discovery at the origin instead of following the path-specific challenge.
      // Both URLs describe the same canonical /mcp resource; this exposes metadata only.
      const discoveryUrl = new URL(request.url);
      if (['GET', 'HEAD'].includes(request.method) && discoveryUrl.pathname === '/.well-known/oauth-protected-resource') {
        discoveryUrl.pathname = '/.well-known/oauth-protected-resource/mcp';
        request = new Request(discoveryUrl, request);
      }
      const response = await provider(env).fetch(request, env, ctx);
      const headers = new Headers(response.headers);
      headers.set('Cache-Control', 'no-store');
      headers.set('Referrer-Policy', 'same-origin');
      headers.set('X-Content-Type-Options', 'nosniff');
      return new Response(response.body, { status: response.status, headers });
    } catch (error) {
      if (error instanceof AuthorizationError) return result(400, 'invalid_authorization_request');
      return result(503, 'mcp_unavailable');
    }
  },
} satisfies ExportedHandler<Env>;
