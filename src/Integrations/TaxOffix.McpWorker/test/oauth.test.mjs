import assert from 'node:assert/strict';
import { before, after, test } from 'node:test';
import { createHash, randomBytes } from 'node:crypto';
import { Miniflare, convertV4MiniflareOptions } from 'miniflare';
import { generateKeyPair, exportJWK, SignJWT } from 'jose';

const origin = 'https://mcp.taxoffix.io', office = 'https://manfer.taxoffix.io';
const userId = '11111111-1111-4111-8111-111111111111', tenantId = '22222222-2222-4222-8222-222222222222';
const officeB = 'https://second-office.taxoffix.io', tenantBId = '33333333-3333-4333-8333-333333333333';
let mf, token, tokenB, jwk, revoked = false;
const outbound = [];

before(async () => {
  const keys = await generateKeyPair('RS256');
  jwk = { ...await exportJWK(keys.publicKey), alg: 'RS256', kid: 'pilot-test' };
  token = await new SignJWT({ tenant_id: tenantId, actor_type: 'TenantAdmin', sid: userId, session_surface: 'workspace' })
    .setProtectedHeader({ alg: 'RS256', kid: 'pilot-test' }).setSubject(userId)
    .setIssuer('TaxVision.Auth').setAudience('TaxVision.Services').setExpirationTime('10m').sign(keys.privateKey);
  tokenB = await new SignJWT({ tenant_id: tenantBId, actor_type: 'TenantAdmin', sid: userId, session_surface: 'workspace' })
    .setProtectedHeader({ alg: 'RS256', kid: 'pilot-test' }).setSubject(userId)
    .setIssuer('TaxVision.Auth').setAudience('TaxVision.Services').setExpirationTime('10m').sign(keys.privateKey);
  mf = new Miniflare(convertV4MiniflareOptions({
    modules: true, scriptPath: 'dist/index.js', compatibilityDate: '2026-12-08',
    compatibilityFlags: ['nodejs_compat', 'global_fetch_strictly_public'], kvNamespaces: ['OAUTH_KV'],
    ratelimits: { MCP_LIMITER: { namespace_id: '1001', simple: { limit: 10000, period: 60 } } },
    bindings: { ENABLED: 'true', MCP_ORIGIN: origin, OFFICE_ORIGIN: office, JWT_ISSUER: 'TaxVision.Auth', JWT_AUDIENCE: 'TaxVision.Services' },
    outboundService: async request => {
      const url = new URL(request.url); outbound.push(url.href);
      assert.ok([office, officeB].includes(url.origin));
      if (url.pathname === '/auth/.well-known/jwks.json') return Response.json({ keys: [jwk] });
      const expectedToken = url.origin === office ? token : tokenB;
      if (request.headers.get('authorization') !== `Bearer ${expectedToken}`) return Response.json({ error: 'wrong_tenant' }, { status: 403 });
      if (revoked) return Response.json({ error: 'revoked' }, { status: 401 });
      if (url.pathname === '/auth/me') return Response.json({ id: userId, name: 'Test', lastName: 'User', actorType: 'TenantAdmin', tenant: { id: url.origin === office ? tenantId : tenantBId, name: 'Test office', subDomain: new URL(url.origin).hostname.split('.')[0] } });
      assert.equal(url.pathname, '/customers/search'); assert.equal(request.method, 'POST');
      return Response.json({ items: [{ id: userId, displayName: 'Test client', status: 'Active', kind: 'Individual', primaryEmail: 'not-returned@example.invalid' }], page: 1, size: 20, totalCount: 1, hasMore: false });
    },
  }));
  await mf.ready;
});
after(async () => { await mf?.dispose(); });
const call = (path, init) => mf.dispatchFetch(origin + path, { redirect: 'manual', ...init });
function saveCookies(response, jar) {
  for (const cookie of response.headers.getSetCookie()) {
    const [pair] = cookie.split(';'), split = pair.indexOf('=');
    jar.set(pair.slice(0, split), pair.slice(split+1));
  }
}
const cookie = jar => [...jar].map(([key, value]) => `${key}=${value}`).join('; ');

async function authorize(scope, selectedOffice = office, options = {}) {
  const registered = await call('/register', { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({
    client_name: '<script>untrusted</script>', redirect_uris: ['https://client.example.invalid/callback'],
    token_endpoint_auth_method: 'none', grant_types: ['authorization_code'], response_types: ['code'],
  }) });
  assert.equal(registered.status, 201);
  const client = await registered.json(), verifier = randomBytes(32).toString('base64url');
  const challenge = createHash('sha256').update(verifier).digest('base64url');
  const query = new URLSearchParams({ client_id: client.client_id, redirect_uri: 'https://client.example.invalid/callback', response_type: 'code', scope, state: 'test-client-state', code_challenge: challenge, code_challenge_method: 'S256', resource: origin+'/mcp' });
  const page = await call('/authorize?' + query);
  assert.equal(page.status, 200);
  // no-referrer makes browsers send Origin: null for this same-origin form POST.
  assert.equal(page.headers.get('referrer-policy'), 'same-origin');
  assert.ok(page.headers.get('content-security-policy').includes(`form-action 'self' https://*.taxoffix.io https://client.example.invalid;`));
  const html = await page.text(); assert.ok(!html.includes('<script>untrusted</script>'));
  const handle = html.match(/name="handle" value="([^"]+)"/)[1], jar = new Map(); saveCookies(page, jar);
  const form = new URLSearchParams({ handle, decision: 'approve', office: new URL(selectedOffice).hostname.split('.')[0] });
  for (const value of scope.split(' ')) form.append('scope', value);
  const approved = await call('/authorize', { method: 'POST', headers: { Origin: origin, Cookie: cookie(jar), 'Content-Type': 'application/x-www-form-urlencoded' }, body: form.toString() });
  assert.equal(approved.status, 303); saveCookies(approved, jar);
  const target = new URL(approved.headers.get('location')); assert.equal(target.origin, selectedOffice);
  const state = new URLSearchParams(target.hash.slice(1)).get('state'), completionBody = JSON.stringify({ state, accessToken: options.accessToken ?? (selectedOffice === office ? token : tokenB) });
  const unbound = await call('/connect/complete', { method:'POST', headers: { Origin: office, 'Content-Type': 'application/json' }, body: completionBody });
  assert.equal(unbound.status, 400);
  const connected = await call('/connect/complete', { method:'POST', headers: { Origin: options.completionOffice ?? selectedOffice, Cookie: cookie(jar), 'Content-Type': 'application/json' }, body: completionBody });
  if (options.expectedStatus) { assert.equal(connected.status, options.expectedStatus); return; }
  assert.equal(connected.status, 200, await connected.clone().text());
  const destination = new URL((await connected.json()).redirectTo); assert.equal(destination.searchParams.get('state'), 'test-client-state');
  assert.ok(destination.searchParams.get('code'));
  assert.equal(destination.searchParams.get('iss'), origin);
  const replay = await call('/connect/complete', { method:'POST', headers: { Origin: office, Cookie: cookie(jar), 'Content-Type': 'application/json' }, body: completionBody });
  assert.equal(replay.status, 400);
  const exchanged = await call('/token', { method: 'POST', headers: { 'Content-Type': 'application/x-www-form-urlencoded' }, body: new URLSearchParams({
    grant_type:'authorization_code', client_id:client.client_id, code:destination.searchParams.get('code'),
    redirect_uri:'https://client.example.invalid/callback', code_verifier:verifier, resource:origin+'/mcp',
  }).toString() });
  assert.equal(exchanged.status, 200, await exchanged.clone().text());
  const access = await exchanged.json(); assert.equal(access.refresh_token, undefined);
  assert.ok(access.expires_in <= 600); assert.notEqual(access.access_token, token);
  return access.access_token;
}

async function rpc(access, method, params = {}) {
  const response = await call('/mcp', { method:'POST', headers: { Authorization:`Bearer ${access}`, 'Content-Type':'application/json', Accept:'application/json, text/event-stream', 'MCP-Protocol-Version':'2025-03-26' }, body:JSON.stringify({ jsonrpc:'2.0', id:1, method, params }) });
  assert.equal(response.status, 200, await response.clone().text()); return response.json();
}

test('unauthenticated requests are challenged and untrusted browser origins are rejected', async () => {
  const response = await call('/mcp', { method:'POST' }); assert.equal(response.status, 401);
  assert.match(response.headers.get('www-authenticate'), /resource_metadata/);
  const cross = await call('/connect/complete', { method:'POST', headers:{Origin:'https://evil.invalid'} }); assert.equal(cross.status, 403);
  const metadataPath = new URL(response.headers.get('www-authenticate').match(/resource_metadata="([^"]+)"/)[1]).pathname;
  const metadata = await call(metadataPath); assert.equal(metadata.status, 200);
  assert.equal((await metadata.json()).resource, origin+'/mcp');
});
test('OAuth consent, browser binding, code exchange and profile-only scope work end to end', async () => {
  const access = await authorize('taxoffix:profile:read');
  const initialized = await rpc(access, 'initialize', { protocolVersion:'2025-03-26', capabilities:{}, clientInfo:{name:'test',version:'1'} });
  assert.equal(initialized.result.serverInfo.name, 'taxoffix');
  const listed = await rpc(access, 'tools/list'); assert.deepEqual(listed.result.tools.map(tool => tool.name), ['get_current_profile', 'search_clients']);
  assert.deepEqual(listed.result.tools.find(tool => tool.name === 'search_clients')._meta.securitySchemes, [{type:'oauth2',scopes:['taxoffix:profile:read','taxoffix:clients:read']}]);
  const beforeDenied = outbound.length;
  const denied = await rpc(access, 'tools/call', {name:'search_clients',arguments:{}}); assert.equal(denied.result.isError, true);
  assert.match(denied.result._meta['mcp/www_authenticate'][0], /insufficient_scope/);
  assert.match(denied.result._meta['mcp/www_authenticate'][0], /error_description=/);
  assert.match(denied.result._meta['mcp/www_authenticate'][0], /taxoffix:clients:read/);
  assert.equal(outbound.length, beforeDenied);
  const profile = await rpc(access, 'tools/call', {name:'get_current_profile',arguments:{}}); assert.equal(JSON.parse(profile.result.content[0].text).officeId, tenantId);
});
test('client scope searches safely and upstream session revocation stops access', async () => {
  const access = await authorize('taxoffix:profile:read taxoffix:clients:read');
  const list = await rpc(access, 'tools/list'); assert.equal(list.result.tools.length, 2);
  assert.equal(list.result.tools.find(tool => tool.name === 'search_clients').inputSchema.additionalProperties, false);
  const search = await rpc(access, 'tools/call', {name:'search_clients',arguments:{term:'Test',size:20,page:1}});
  assert.equal(search.result.isError, undefined);
  const data = JSON.parse(search.result.content[0].text); assert.equal(data.items[0].displayName, 'Test client'); assert.equal(data.items[0].primaryEmail, undefined);
  revoked = true;
  try { const blocked = await rpc(access, 'tools/call', {name:'get_current_profile',arguments:{}}); assert.equal(blocked.result.isError, true); assert.match(blocked.result._meta['mcp/www_authenticate'][0], /invalid_token/); }
  finally { revoked = false; }
  assert.ok(outbound.every(url => [office, officeB].includes(new URL(url).origin)));
});


test('two offices get independent grants and tool routing, with tenant overrides refused', async () => {
  const first = await authorize('taxoffix:profile:read taxoffix:clients:read', office);
  const second = await authorize('taxoffix:profile:read taxoffix:clients:read', officeB);
  for (const [access, expectedTenant, expectedOffice] of [[first, tenantId, office], [second, tenantBId, officeB]]) {
    const profile = await rpc(access, 'tools/call', {name:'get_current_profile',arguments:{}});
    assert.equal(JSON.parse(profile.result.content[0].text).officeId, expectedTenant);
    const start = outbound.length;
    const search = await rpc(access, 'tools/call', {name:'search_clients',arguments:{size:1}});
    assert.equal(search.result.isError, undefined);
    assert.ok(outbound.slice(start).every(url => new URL(url).origin === expectedOffice));
    const overridden = await rpc(access, 'tools/call', {name:'search_clients',arguments:{tenantId:tenantBId,officeOrigin:officeB}});
    assert.ok(overridden.error || overridden.result?.isError);
  }
});
test('a different office cannot redeem an upstream state or present another tenant token', async () => {
  await authorize('taxoffix:profile:read', office, {completionOffice:officeB, expectedStatus:403});
  await authorize('taxoffix:profile:read', officeB, {accessToken:token, expectedStatus:403});
});
test('CORS accepts only exact office origins and refuses system/external hosts', async () => {
  for (const origin of [office, officeB]) {
    const preflight = await call('/connect/complete', {method:'OPTIONS',headers:{Origin:origin}});
    assert.equal(preflight.status,204); assert.equal(preflight.headers.get('access-control-allow-origin'),origin);
  }
  for (const origin of ['null','https://api.taxoffix.io','https://portal.taxoffix.io','https://second-office.taxoffix.io.evil.invalid','https://nested.office.taxoffix.io']) {
    const preflight = await call('/connect/complete', {method:'OPTIONS',headers:{Origin:origin}}); assert.equal(preflight.status,403);
    assert.equal(preflight.headers.get('access-control-allow-origin'),null);
  }
});


test('origin-level OAuth discovery aliases the canonical path-specific protected resource', async () => {
  const root = await call('/.well-known/oauth-protected-resource');
  const canonical = await call('/.well-known/oauth-protected-resource/mcp');
  assert.equal(root.status, 200); assert.equal(canonical.status, 200);
  assert.match(root.headers.get('content-type'), /application\/json/);
  const metadata = await root.json(); assert.deepEqual(metadata, await canonical.json());
  assert.equal(metadata.resource, origin+'/mcp');
  assert.deepEqual(metadata.authorization_servers, [origin]);
  const authorizationServer = await call('/.well-known/oauth-authorization-server');
  assert.equal(authorizationServer.status, 200);
  const discovery = await authorizationServer.json();
  assert.equal(discovery.issuer, metadata.authorization_servers[0]);
  assert.equal(discovery.authorization_endpoint, origin+'/authorize');
  assert.equal(discovery.token_endpoint, origin+'/token');
  assert.ok(discovery.code_challenge_methods_supported.includes('S256'));
});
