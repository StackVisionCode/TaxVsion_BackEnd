import type {
  PermissionSubject,
  PlatformBypass,
  PlatformBypassLevel,
  RequiredPermission,
} from '../../domain/shared/permissions.js';

export type { PlatformBypassLevel } from '../../domain/shared/permissions.js';

/** Misma clave que escribe Auth (RedisPlatformAuthorizationModeStore) y lee .NET (PlatformBypassMode). */
export const PLATFORM_BYPASS_REDIS_KEY = 'authz:platform-mode';

const CACHE_TTL_MS = 30_000;
const LEVELS: readonly PlatformBypassLevel[] = ['Legacy', 'Observe', 'Enforce'];

export interface PlatformBypassModeDeps {
  /** Valor crudo de la clave (JSON que escribe Auth), o null si no hay. */
  readonly read: () => Promise<string | null>;
  /** Clave del servicio en `serviceModes`; gana sobre el modo global. */
  readonly serviceKey: string;
  readonly logger: { warn(fields: Record<string, unknown>, message: string): void };
  readonly defaultMode?: PlatformBypassLevel;
  readonly now?: () => number;
}

function parseLevel(value: unknown): PlatformBypassLevel | undefined {
  if (typeof value !== 'string') return undefined;
  return LEVELS.find((level) => level.toLowerCase() === value.toLowerCase());
}

/**
 * V2-F1-L15 — modo del pasa todo para Communication: cache de 30 s, una sola lectura a la vez y, si
 * Redis falla o el valor no se entiende, el ultimo valor conocido. Sin valor guardado rige el modo
 * por defecto (`Enforce`, orden del dueño).
 */
export function createPlatformBypassMode(deps: PlatformBypassModeDeps): PlatformBypass {
  const now = deps.now ?? Date.now;
  const defaultMode = deps.defaultMode ?? 'Enforce';
  let current: PlatformBypassLevel = defaultMode;
  let expiresAtMs = Number.NEGATIVE_INFINITY;
  let refreshing: Promise<PlatformBypassLevel> | undefined;

  async function refresh(): Promise<PlatformBypassLevel> {
    let raw: string | null;
    try {
      raw = await deps.read();
    } catch (err) {
      deps.logger.warn(
        { err: (err as Error).message, mode: current },
        'Platform bypass mode unavailable; keeping last known mode',
      );
      return current;
    }
    if (raw === null) return defaultMode;

    try {
      const stored = JSON.parse(raw) as { globalMode?: unknown; serviceModes?: Record<string, unknown> };
      const parsed = parseLevel(stored.serviceModes?.[deps.serviceKey] ?? stored.globalMode);
      if (parsed) return parsed;
    } catch {
      // Valor ilegible: se queda el ultimo conocido.
    }
    deps.logger.warn({ mode: current }, 'Platform bypass mode has an invalid value; keeping last known mode');
    return current;
  }

  return {
    async current(): Promise<PlatformBypassLevel> {
      if (now() < expiresAtMs) return current;
      if (!refreshing) {
        refreshing = refresh().then((level) => {
          current = level;
          expiresAtMs = now() + CACHE_TTL_MS;
          refreshing = undefined;
          return level;
        });
      }
      return refreshing;
    },

    recordWouldDeny(subject: PermissionSubject, required: RequiredPermission, code: string): void {
      // Sin PII: ids, permiso y codigo. `service` ya lo pone el logger base.
      deps.logger.warn(
        {
          event: 'authz.platform_bypass.would_deny',
          serviceKey: deps.serviceKey,
          userId: subject.userId,
          permission: required,
          code,
        },
        'authz.platform_bypass.would_deny',
      );
    },
  };
}
