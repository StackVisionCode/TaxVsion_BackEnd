import assert from 'node:assert/strict';
import { test } from 'node:test';
import { generateKeyPair, exportJWK, SignJWT } from 'jose';
import { officeOrigin, officeFromSlug, scopedOffice, tokenLifetime, PROFILE_SCOPE, type Env, type GrantProps } from '../src/config.ts';
import { authenticateCrm, boundedJson, currentProfile, gatewayCall, searchClients, validateClaims } from '../src/gateway.ts';

const userId = '11111111-1111-4111-8111-111111111111';
const tenantId = '22222222-2222-4222-8222-222222222222';
const env = { OFFICE_ORIGIN: 'https://manfer.taxoffix.io', JWT_ISSUER: 'TaxVision.Auth', JWT_AUDIENCE: 'TaxVision.Services' } as Env;
const props: GrantProps = { userId, tenantId, officeOrigin: env.OFFICE_ORIGIN, accessToken: 'test-only', expiresAt: Math.floor(Date.now()/1000)+600, scopes: [PROFILE_SCOPE] };
const json = (body: unknown) => Response.json(body);
const me = { id: userId, name: 'Test', lastName: 'User', email: 'not-returned@example.invalid', actorType: 'TenantAdmin', tenant: { id: tenantId, name: 'Test office', subDomain: 'manfer' } };

test('office configuration rejects arbitrary hosts, credentials, paths and non-TLS URLs', () => {
  for (const OFFICE_ORIGIN of ['http://manfer.taxoffix.io', 'https://api.taxoffix.io', 'https://evil.invalid', 'https://manfer.taxoffix.io/path', 'https://user@manfer.taxoffix.io', 'https://manfer.taxoffix.io/']) {
    assert.throws(() => officeOrigin({ OFFICE_ORIGIN }));
  }
});

test('MCP lifetime never outlives the CRM token, and refuses nearly expired sessions', () => {
  assert.equal(tokenLifetime({ expiresAt: 2000 }, 1000000), 900);
  assert.equal(tokenLifetime({ expiresAt: 1100 }, 1000000), 95);
  assert.throws(() => tokenLifetime({ expiresAt: 1050 }, 1000000));
});

test('restricted or non-workspace identities cannot become grants', () => {
  const valid = { sub: userId, tenant_id: tenantId, exp: props.expiresAt, actor_type: 'TenantAdmin' };
  assert.equal(validateClaims(valid).tenantId, tenantId);
  for (const patch of [{ actor_type: 'PlatformAdmin' }, { actor_type: 'CustomerPortal' }, { actor_type: 'Service' }, { mfa_enroll: 'pending' }, { pwd_change: 'required' }, { op_attest: 'required' }, { tenant_access: 'export_only' }, { surface: 'account' }, { session_surface: 'platform_console' }]) {
    assert.throws(() => validateClaims({ ...valid, ...patch }));
  }
});

test('gateway rejects redirects without forwarding the bearer to their destination', async () => {
  let calls = 0;
  await assert.rejects(() => gatewayCall(env, 'test-only', 'me', undefined, async request => {
    calls++;
    assert.equal(request.redirect, 'manual');
    return new Response(null, { status: 302, headers: { Location: 'https://attacker.invalid' } });
  }));
  assert.equal(calls, 1);
});

test('search uses the allowlisted read-only POST and strips contact/tax fields', async () => {
  const data = await searchClients(env, props, { term: 'Test', page: 1, size: 2 }, async request => {
    assert.equal(request.url, 'https://manfer.taxoffix.io/customers/search');
    assert.equal(request.method, 'POST');
    assert.equal(new URL(request.url).search, '');
    assert.equal((await request.json() as { term: string }).term, 'Test');
    return json({ items: [{ id: userId, displayName: 'Test client', status: 'Active', kind: 'Individual', primaryEmail: 'hidden@example.invalid', taxIdentifier: 'never-returned' }], page: 1, size: 2, totalCount: 1, hasMore: false });
  });
  assert.deepEqual(Object.keys(data.items[0]).sort(), ['displayName', 'id', 'kind', 'status']);
});

test('search accepts .NET GUIDs that are not RFC 9562 UUIDs', async () => {
  const id = '5de09840-b680-449e-4809-08de70045a41';
  const data = await searchClients(env, props, {}, async () => json({ items: [{ id, displayName: 'Test client', status: 'Active', kind: 'Individual' }], page: 1, size: 20, totalCount: 1, hasMore: false }));
  assert.equal(data.items[0].id, id);
});

test('search refuses arbitrary URLs, tenant overrides, oversized pages and invalid terms', async () => {
  for (const input of [{ url: 'https://evil.invalid' }, { tenantId }, { size: 51 }, { page: 0 }, { term: 'x' }]) {
    let fetched = false;
    await assert.rejects(() => searchClients(env, props, input, async () => { fetched=true; return json({}); }));
    assert.equal(fetched, false);
  }
});

test('cross-office grants and profile mismatches fail closed', async () => {
  await assert.rejects(() => currentProfile(env, { ...props, officeOrigin: 'https://other.taxoffix.io' }, async () => json(me)));
  await assert.rejects(() => currentProfile(env, props, async () => json({ ...me, tenant: { ...me.tenant, id: userId } })));
  const profile = await currentProfile(env, props, async () => json(me));
  assert.equal('email' in profile, false);
});

test('upstream HTML and excessive responses are rejected', async () => {
  await assert.rejects(() => boundedJson(new Response('<html>Access</html>', { headers: { 'Content-Type': 'text/html' } })));
  await assert.rejects(() => boundedJson(json({ huge: 'x'.repeat(600000) })));
});

test('authenticateCrm verifies signature, audience and live office identity', async () => {
  const { publicKey, privateKey } = await generateKeyPair('RS256');
  const jwk = { ...await exportJWK(publicKey), kid: 'test-key', alg: 'RS256' };
  const sign = (audience: string) => new SignJWT({ tenant_id: tenantId, sid: userId, actor_type: 'TenantAdmin' })
    .setProtectedHeader({ alg: 'RS256', kid: 'test-key' }).setSubject(userId).setIssuer(env.JWT_ISSUER)
    .setAudience(audience).setExpirationTime('10m').sign(privateKey);
  const fakeGateway = async (request: Request) => request.url.endsWith('jwks.json') ? json({ keys: [jwk] }) : json(me);
  const identity = await authenticateCrm(env, await sign(env.JWT_AUDIENCE), fakeGateway);
  assert.equal(identity.tenantId, tenantId);
  const wrongAudience = await sign('wrong-audience');
  await assert.rejects(() => authenticateCrm(env, wrongAudience, fakeGateway));
  await assert.rejects(() => authenticateCrm(env, 'bad.token.signature', fakeGateway));
});


test('office selection accepts tenant slugs only and cannot select infrastructure or external hosts', () => {
  for (const slug of ['manfer','second-office','office123']) assert.equal(officeFromSlug(slug), `https://${slug}.taxoffix.io`);
  for (const slug of ['','api','app','mcp','portal','auth','admin','https://evil.invalid','office.evil.invalid','office/evil','office:443','-office','office-','a'.repeat(64)]) assert.throws(() => officeFromSlug(slug));
  assert.equal(scopedOffice(env, 'https://second-office.taxoffix.io').OFFICE_ORIGIN, 'https://second-office.taxoffix.io');
});
