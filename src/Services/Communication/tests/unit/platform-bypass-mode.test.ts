import { randomUUID } from 'node:crypto';
import { afterEach, describe, expect, it, vi } from 'vitest';
import {
  checkPermission,
  configurePlatformBypass,
  CommunicationPermissions,
  type PermissionSubject,
} from '../../src/domain/shared/permissions.js';
import {
  createPlatformBypassMode,
  PLATFORM_BYPASS_REDIS_KEY,
  type PlatformBypassLevel,
} from '../../src/infrastructure/authorization/platform-bypass-mode.js';
import type { UserPermissionsProjectionRepository } from '../../src/application/ports/user-permissions-projection-repository.js';

const PLATFORM_TENANT = '00000000-0000-0000-0000-000000000001';

function operator(): PermissionSubject {
  return {
    userId: randomUUID(),
    tenantId: PLATFORM_TENANT,
    actorType: 'PlatformAdmin',
    permissionVersion: 1,
  };
}

/** Proyeccion que concede exactamente los permisos que se le pasan. */
function projection(permissions: readonly string[]): UserPermissionsProjectionRepository {
  return {
    async findByUserId(userId: string) {
      return {
        userId,
        tenantId: PLATFORM_TENANT,
        permissions,
        permissionVersion: 1,
        roleIds: [],
        actorType: 'PlatformAdmin',
        isActive: true,
        updatedAtUtc: new Date(),
      };
    },
  } as unknown as UserPermissionsProjectionRepository;
}

function stored(globalMode: string, communication?: string): string {
  return JSON.stringify({
    version: 2,
    globalMode,
    serviceModes: communication ? { communication } : {},
  });
}

function modeReturning(level: PlatformBypassLevel, warn = vi.fn()) {
  return createPlatformBypassMode({
    read: async () => stored(level),
    serviceKey: 'communication',
    logger: { warn },
  });
}

afterEach(() => configurePlatformBypass(undefined));

describe('V2-F1-L15 — modo del pasa todo de PlatformAdmin', () => {
  it('reads the same key that Auth writes', () => {
    expect(PLATFORM_BYPASS_REDIS_KEY).toBe('authz:platform-mode');
  });

  it('legacy lets the operator pass', async () => {
    configurePlatformBypass(modeReturning('Legacy'));

    const result = await checkPermission(operator(), CommunicationPermissions.ChatStart, projection([]));

    expect(result.allowed).toBe(true);
  });

  it('without a configured mode the operator passes as today', async () => {
    const result = await checkPermission(operator(), CommunicationPermissions.ChatStart, projection([]));

    expect(result.allowed).toBe(true);
  });

  it('observe records would-deny and lets pass', async () => {
    const warn = vi.fn();
    configurePlatformBypass(modeReturning('Observe', warn));
    const subject = operator();

    const result = await checkPermission(subject, CommunicationPermissions.ChatStart, projection([]));

    expect(result.allowed).toBe(true);
    expect(warn).toHaveBeenCalledWith(
      expect.objectContaining({
        event: 'authz.platform_bypass.would_deny',
        userId: subject.userId,
        permission: CommunicationPermissions.ChatStart,
      }),
      'authz.platform_bypass.would_deny',
    );
  });

  it('would-deny does not repeat the logger service field', async () => {
    const warn = vi.fn();
    configurePlatformBypass(modeReturning('Observe', warn));

    await checkPermission(operator(), CommunicationPermissions.ChatStart, projection([]));

    const [fields] = warn.mock.calls[0] as [Record<string, unknown>];
    expect(fields).not.toHaveProperty('service');
    expect(fields).toMatchObject({ serviceKey: 'communication' });
  });

  it('observe does not record when the operator has the permission', async () => {
    const warn = vi.fn();
    configurePlatformBypass(modeReturning('Observe', warn));

    const result = await checkPermission(
      operator(),
      CommunicationPermissions.ChatStart,
      projection([CommunicationPermissions.ChatStart]),
    );

    expect(result.allowed).toBe(true);
    expect(warn).not.toHaveBeenCalled();
  });

  it('enforce denies an operator without the permission', async () => {
    configurePlatformBypass(modeReturning('Enforce'));

    const result = await checkPermission(operator(), CommunicationPermissions.ChatStart, projection([]));

    expect(result).toMatchObject({ allowed: false, code: 'Auth.Forbidden' });
  });

  it('enforce allows an operator with the permission', async () => {
    configurePlatformBypass(modeReturning('Enforce'));

    const result = await checkPermission(
      operator(),
      CommunicationPermissions.ChatStart,
      projection([CommunicationPermissions.ChatStart]),
    );

    expect(result.allowed).toBe(true);
  });
});

describe('V2-F1-L15 — lector del modo', () => {
  function reader(
    read: () => Promise<string | null>,
    now: () => number = () => 0,
    defaultMode?: PlatformBypassLevel,
  ) {
    return createPlatformBypassMode({
      read,
      serviceKey: 'communication',
      logger: { warn: vi.fn() },
      now,
      ...(defaultMode ? { defaultMode } : {}),
    });
  }

  it('without a value the mode is enforce', async () => {
    expect(await reader(async () => null).current()).toBe('Enforce');
  });

  it('without a value the configured default applies', async () => {
    expect(
      await reader(
        async () => null,
        () => 0,
        'Observe',
      ).current(),
    ).toBe('Observe');
  });

  it('the communication mode overrides the global mode', async () => {
    expect(await reader(async () => stored('Enforce', 'Observe')).current()).toBe('Observe');
  });

  it('caches the value for 30 seconds', async () => {
    let value = stored('Observe');
    let clock = 0;
    const read = vi.fn(async () => value);
    const mode = reader(read, () => clock);

    expect(await mode.current()).toBe('Observe');
    value = stored('Enforce');
    clock = 29_000;
    expect(await mode.current()).toBe('Observe');
    clock = 31_000;
    expect(await mode.current()).toBe('Enforce');
    expect(read).toHaveBeenCalledTimes(2);
  });

  it('redis down keeps the last known mode', async () => {
    let fail = false;
    let clock = 0;
    const mode = reader(
      async () => {
        if (fail) throw new Error('Redis is down');
        return stored('Observe');
      },
      () => clock,
    );
    expect(await mode.current()).toBe('Observe');

    fail = true;
    clock = 31_000;

    expect(await mode.current()).toBe('Observe');
  });

  it('an invalid value keeps the last known mode', async () => {
    let value = stored('Enforce');
    let clock = 0;
    const mode = reader(
      async () => value,
      () => clock,
    );
    expect(await mode.current()).toBe('Enforce');

    value = 'not json';
    clock = 31_000;

    expect(await mode.current()).toBe('Enforce');
  });
});
