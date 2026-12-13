import { describe, expect, it, vi } from 'vitest';

const turn = vi.hoisted(() => ({ staticAuthSecret: 'test-only-secret', urls: ['turn:turn.example.test:3478'] as string[] }));

vi.mock('../../src/infrastructure/config.js', () => ({ config: { turn } }));
vi.mock('../../src/infrastructure/logger/logger.js', () => ({ logger: { warn: vi.fn() } }));

const { HmacTurnCredentialFactory } = await import('../../src/infrastructure/turn/hmac-turn-credential-factory.js');

// F3-07 (CG-09, D-44): solo nuestro STUN/TURN; nunca el STUN público de Google.
describe('TURN ice servers (CG-09)', () => {
  const urlsOf = () =>
    new HmacTurnCredentialFactory()
      .issue({ tenantId: 't', userId: 'u', ttlSeconds: 60 })
      .iceServers.map((s) => s.urls);

  it('offers only our own STUN and TURN', () => {
    turn.staticAuthSecret = 'test-only-secret';
    expect(urlsOf()).toEqual(['stun:turn.example.test:3478', 'turn:turn.example.test:3478']);
  });

  it('without TURN configured it offers no third-party server', () => {
    turn.staticAuthSecret = '';
    expect(urlsOf().join(',')).not.toContain('google');
  });
});
