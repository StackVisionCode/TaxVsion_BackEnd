import assert from 'node:assert/strict';
import { before, after, test } from 'node:test';
import { createHash, randomBytes } from 'node:crypto';
import { Miniflare, convertV4MiniflareOptions } from 'miniflare';
import { generateKeyPair, exportJWK, SignJWT } from 'jose';

const origin = 'https://mcp.taxoffix.io', office = 'https://manfer.taxoffix.io';
const userId = '11111111-1111-4111-8111-111111111111', tenantId = '22222222-2222-4222-8222-222222222222';
let mf, token, jwk, revoked = false;
const outbound = [];

before(async () => {
  const keys = await generateKeyPair('RS256');
  jwk = { ...await exportJWK(keys.publicKey), alg: 'RS256', kid: 'pilot-test' };
  token = await new SignJWT({ tenant_id: tenantId, actor_type: 'TenantAdmin', sid: userId, session_surface: 'workspace' })
    .setProtectedHeader({ alg: 'RS256', kid: 'pilot-test' }).setSubject(userId)
    .setIssuer('TaxVision.Auth').setAudience('TaxVision.Services').setExpirationTime('10m').sign(keys.privateKey);
  mf = new Miniflare(convertV4MiniflareOptions({
    modules: true, scriptPath: 'dist/index.js', compatibilityDate: '2026-12-08',
    compatibilityFlags: ['nodejs_compat', 'global_fetch_strictly_public'], kvNamespaces: ['OAUTH_KV'],
    ratelimits: { MCP_LIMITER: { namespace_id: '1001', simple: { limit: 10000, period: 60 } } },
    bindings: { ENABLED: 'true', MCP_ORIGIN: origin, OFFICE_ORIGIN: office, JWT_ISSUER: 'TaxVision.Auth', JWT_AUDIENCE: 'TaxVision.Services' },
    outboundService: async request => {
      const url = new URL(request.url); outbound.push(url.href);
      assert.equal(url.origin, office);
      if (url.pathname === '/auth/.well-known/jwks.json') return Response.json({ keys: [jwk] });
      assert.equal(request.headers.get('authorization'), `Bearer ${token}`);
      if (revoked) return Response.json({ error: 'revoked' }, { status: 401 });
      if (url.pathname === '/auth/me') return Response.json({ id: userId, name: 'Test', lastName: 'User', actorType: 'TenantAdmin', tenant: { id: tenantId, name: 'Test office', subDomain: 'manfer' } });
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

async function authorize(scope) {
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
  assert.ok(page.headers.get('content-security-policy').includes(`form-action 'self' ${office} https://client.example.invalid;`));
  const html = await page.text(); assert.ok(!html.includes('<script>untrusted</script>'));
  const handle = html.match(/name="handle" value="([^"]+)"/)[1], jar = new Map(); saveCookies(page, jar);
  const form = new URLSearchParams({ handle, decision: 'approve' });
  for (const value of scope.split(' ')) form.append('scope', value);
  const approved = await call('/authorize', { method: 'POST', headers: { Origin: origin, Cookie: cookie(jar), 'Content-Type': 'application/x-www-form-urlencoded' }, body: form.toString() });
  assert.equal(approved.status, 303); saveCookies(approved, jar);
  const target = new URL(approved.headers.get('location')); assert.equal(target.origin, office);
  const state = new URLSearchParams(target.hash.slice(1)).get('state'), completionBody = JSON.stringify({ state, accessToken: token });
  const unbound = await call('/connect/complete', { method:'POST', headers: { Origin: office, 'Content-Type': 'application/json' }, body: completionBody });
  assert.equal(unbound.status, 400);
  const connected = await call('/connect/complete', { method:'POST', headers: { Origin: office, Cookie: cookie(jar), 'Content-Type': 'application/json' }, body: completionBody });
  assert.equal(connected.status, 200, await connected.clone().text());
  const destination = new URL((await connected.json()).redirectTo); assert.equal(destination.searchParams.get('state'), 'test-client-state');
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
  const listed = await rpc(access, 'tools/list'); assert.deepEqual(listed.result.tools.map(tool => tool.name), ['get_current_profile']);
  const denied = await rpc(access, 'tools/call', {name:'search_clients',arguments:{}}); assert.ok(denied.error || denied.result?.isError);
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
  try { const blocked = await rpc(access, 'tools/call', {name:'get_current_profile',arguments:{}}); assert.equal(blocked.result.isError, true); assert.equal(blocked.result.content[0].text, 'session_expired'); }
  finally { revoked = false; }
  assert.ok(outbound.every(url => new URL(url).origin === office));
});
