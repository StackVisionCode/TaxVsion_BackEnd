import type { UserPermissionsProjectionRepository } from '../ports/user-permissions-projection-repository.js';
import type { UserDirectoryRepository } from '../ports/user-directory-repository.js';
import type { RolePermissionsProjectionRepository } from '../ports/role-permissions-projection-repository.js';
import type { CustomerPortalAccountRepository } from '../ports/customer-portal-account-repository.js';
import type { IncomingEnvelope } from '../ports/event-consumer.js';
import type { RealtimeEmitter } from '../ports/realtime-emitter.js';
import type { SocketSessionTerminator } from '../ports/socket-session-terminator.js';
import { releaseAgentSupportTickets, type SupportHandoverDeps } from '../use-cases/offboarding-handover.js';
import { invalidatePermissionCache } from '../../domain/shared/permissions.js';
import { logger } from '../../infrastructure/logger/logger.js';
import { emitUserProfileChanged, readOptionalGuid } from './user-profile-realtime.js';
import {
  NotificationSocketEvents,
  type AccessChangedDto,
} from '../../contracts/socket/notification-socket-events.js';

/**
 * Auth consumers — mantienen al dia cuatro proyecciones locales:
 *   - `UserPermissionsProjection`: autorizacion fuera del request/socket.
 *   - `UserDirectoryEntry`: displayName real para payloads de chat/call/meeting
 *     (cierra el placeholder userId-como-nombre documentado en chat-handlers.ts).
 *   - `RolePermissionsProjection` (Fase 2): cache de soporte para recomputar la union de
 *     permisos de un usuario multi-rol cuando cambia UN rol — ver el handler de
 *     `auth.role.permissions_changed.v1` mas abajo.
 *   - `CustomerPortalAccount` (Fase 6, notificaciones dinamicas): (CustomerId -> UserId de
 *     portal activo), para poder notificar a un cliente cuando firma un documento sin
 *     llamar a Auth de forma sincrona.
 */
export function bindAuthConsumers(
  register: (eventType: string, handler: (env: IncomingEnvelope) => Promise<void>) => void,
  deps: {
    userPermissions: UserPermissionsProjectionRepository;
    userDirectory: UserDirectoryRepository;
    rolePermissions: RolePermissionsProjectionRepository;
    customerPortalAccounts: CustomerPortalAccountRepository;
    /** Opcional: sin emisor los consumers siguen proyectando, solo no avisan en vivo. */
    emitter?: RealtimeEmitter;
    /** Cierra los sockets del usuario dado de baja. */
    sessionTerminator?: SocketSessionTerminator;
    /** V2-F1-L11: al desactivar a un agente de plataforma, sus tickets vuelven a la cola. */
    supportHandover?: { platformTenantId: string } & Pick<
      SupportHandoverDeps,
      'supportTickets' | 'conversations' | 'conversationAudit'
    >;
  },
): void {
  /**
   * Avisa al usuario que su acceso cambio para que vuelva a pedir `GET /auth/me/access`. Sin esto, el
   * CRM se queda con el sidebar y los botones de antes hasta que alguien recargue: el 403 llega
   * despues, al hacer clic, que es justo la experiencia que A5 viene a arreglar.
   */
  function announceUserAccessChanged(tenantId: string, userId: string, permissionsVersion: number | null): void {
    if (!deps.emitter) return;
    const payload: AccessChangedDto = { scope: 'user', permissionsVersion };
    deps.emitter.emitToUser({
      tenantId,
      userId,
      event: NotificationSocketEvents.AccessChanged,
      envelope: {
        eventId: crypto.randomUUID(),
        correlationId: '',
        emittedAtUtc: new Date().toISOString(),
        payload,
      },
    });
  }
  /** Dar o quitar el rol de administrador cambia el tipo de actor; la actividad no la decide este evento. */
  async function syncDirectoryActorType(userId: string, actorType: string): Promise<void> {
    const entry = await deps.userDirectory.findByUserId(userId);
    if (!entry || entry.actorType === actorType) return;
    await deps.userDirectory.upsert({
      userId,
      tenantId: entry.tenantId,
      displayName: entry.displayName,
      email: entry.email,
      isActive: entry.isActive,
      actorType,
    });
  }

  register('auth.user.roles_changed.v1', async (env) => {
    const userId = getString(env.payload, 'userId') ?? getString(env.payload, 'UserId');
    if (!userId) return;
    // Nombres de campo de UserRolesChangedIntegrationEvent.cs — Wolverine serializa el
    // envelope en camelCase sobre RabbitMQ (no PascalCase como el nombre del campo C#), asi
    // que hay que aceptar ambas formas. Antes se leia solo 'PermissionCodes'/'PermissionsVersion'/
    // 'RoleIds' (PascalCase), que nunca matcheaban contra el payload real ('permissionCodes'/
    // 'permissionsVersion'/'roleIds') — esta proyeccion quedaba siempre vacia en silencio.
    // Gap real encontrado en produccion post-Fase 7.5.9, no solo el de Fase 1 original.
    const permissions = getStringArray(env.payload, 'permissionCodes', 'PermissionCodes');
    const permVersion = getNumber(env.payload, 'permissionsVersion', 'PermissionsVersion') ?? 1;
    // Fase 2 del plan de notificaciones dinamicas — RoleIds, para poder correlacionar
    // "a este usuario le pega este cambio" cuando llegue RolePermissionsChangedIntegrationEvent.
    const roleIds = getStringArray(env.payload, 'roleIds', 'RoleIds');
    const actorType =
      getString(env.payload, 'actorType') ?? getString(env.payload, 'ActorType') ?? 'TenantEmployee';
    await deps.userPermissions.upsert({
      userId,
      tenantId: env.tenantId,
      permissions,
      permissionVersion: permVersion,
      roleIds,
      actorType,
      isActive: true,
      updatedAtUtc: new Date(),
    });
    await syncDirectoryActorType(userId, actorType);
    announceUserAccessChanged(env.tenantId, userId, permVersion);
  });

  register('auth.user.registered.v1', async (env) => {
    const userId = getString(env.payload, 'userId') ?? getString(env.payload, 'UserId');
    if (!userId) return;
    const actorType =
      getString(env.payload, 'actorType') ?? getString(env.payload, 'ActorType') ?? 'TenantEmployee';
    // UserRegisteredIntegrationEvent NO transporta permisos, asi que este handler no puede
    // afirmar nada sobre ellos. Con `upsert` escribia `permissions: []` tambien en el UPDATE y,
    // como el consumer corre con prefetch > 1 (sin orden garantizado entre eventos), si este
    // llegaba DESPUES de `roles_changed` borraba los permisos buenos: usuario fail-closed en
    // Communication, sin excepcion ni dead-letter. Medido en vivo sobre 2 usuarios reales.
    await deps.userPermissions.upsertIdentityPreservingPermissions({
      userId,
      tenantId: env.tenantId,
      actorType,
      isActive: true,
      updatedAtUtc: new Date(),
    });

    const email = getString(env.payload, 'email') ?? getString(env.payload, 'Email');
    if (email) {
      // Name/LastName son opcionales en UserRegisteredIntegrationEvent (compat
      // con consumers viejos). Si faltan (evento de una version anterior de Auth
      // durante un rolling deploy), usamos el email como displayName — sigue
      // siendo legible, a diferencia del userId (UUID) que usan los handlers de
      // socket como placeholder cuando no hay entrada en el directorio.
      const name = getString(env.payload, 'name') ?? getString(env.payload, 'Name');
      const lastName = getString(env.payload, 'lastName') ?? getString(env.payload, 'LastName');
      const displayName = name && lastName ? `${name} ${lastName}` : email;
      await deps.userDirectory.upsert({
        userId,
        tenantId: env.tenantId,
        displayName,
        email,
        isActive: true,
        actorType,
      });
    }

    // Fase 6: solo los usuarios de portal traen CustomerId — un TenantEmployee no tiene uno.
    const customerId = getString(env.payload, 'customerId') ?? getString(env.payload, 'CustomerId');
    if (actorType === 'CustomerPortal' && customerId) {
      await deps.customerPortalAccounts.upsert({ customerId, tenantId: env.tenantId, userId });
    }
  });

  register('auth.user.profile_updated.v1', async (env) => {
    const userId = getString(env.payload, 'userId') ?? getString(env.payload, 'UserId');
    const name = getString(env.payload, 'name') ?? getString(env.payload, 'Name');
    const lastName = getString(env.payload, 'lastName') ?? getString(env.payload, 'LastName');
    if (!userId || !name || !lastName) return;
    const displayName = `${name} ${lastName}`;
    // F5: el evento trae siempre la foto vigente. Clave ausente = publicador viejo → no tocar la guardada.
    const avatarFileId = readOptionalGuid(env.payload, 'avatarFileId', 'AvatarFileId');

    // No creamos una entrada nueva aqui: sin Email (que este evento no lleva)
    // escribiriamos un directory entry incompleto. Si `registered` aun no proceso
    // (orden de entrega no garantizado entre eventos), la reconciliacion contra Auth
    // (user-directory-reconciliation-scheduler) repara la fila con nombre y foto.
    const existing = await deps.userDirectory.findByUserId(userId);
    if (existing) {
      await deps.userDirectory.upsert({
        userId,
        tenantId: env.tenantId,
        displayName,
        email: existing.email,
        isActive: existing.isActive,
        ...(avatarFileId !== undefined ? { avatarFileId } : {}),
      });
    } else {
      logger.debug({ userId }, 'profile_updated without directory entry; reconciliation will repair it');
    }

    // Sin fila ni foto en el evento no hay valor fiable que anunciar.
    const currentAvatar = avatarFileId !== undefined ? avatarFileId : existing?.avatarFileId;
    if (deps.emitter && currentAvatar !== undefined) {
      emitUserProfileChanged(
        deps.emitter,
        env.tenantId,
        { userId, displayName, avatarFileId: currentAvatar },
        env.correlationId,
      );
    }
  });

  // D-7: suspender solo bloquea el acceso (lo corta Auth y estas proyecciones). NO saca de los grupos:
  // es reversible y reactivar no lo devolveria. La salida de grupos es solo del retiro (offboarding-consumers).
  // Orden: con prefetch 20 y reintentos un desactivar viejo puede llegar despues de un reactivar nuevo;
  // cada proyeccion guarda la fecha del aviso (occurredOn) y descarta los mas viejos.
  register('auth.user.deactivated.v1', async (env) => {
    const userId = getString(env.payload, 'userId') ?? getString(env.payload, 'UserId');
    if (!userId) return;
    const at = statusChangedAt(env);
    await deps.userPermissions.markInactive(userId, new Date(), at);
    await deps.userDirectory.markInactive(userId, at);
    await deps.customerPortalAccounts.markInactiveByUserId(userId, at);
    invalidatePermissionCache(userId);
    await deps.sessionTerminator?.disconnectUser(env.tenantId, userId);
    // Solo la oficina de plataforma tiene agentes; liberar un ticket ya libre no hace nada (idempotente).
    const handover = deps.supportHandover;
    if (handover && env.tenantId.toLowerCase() === handover.platformTenantId.toLowerCase()) {
      await releaseAgentSupportTickets(
        {
          tenantId: env.tenantId,
          leaverUserId: userId,
          leaverDisplayName: null,
          successor: null,
          offboardedByUserId: null,
          correlationId: env.correlationId ?? '',
        },
        { ...handover, emitter: deps.emitter },
      );
    }
  });

  // Contraparte de `deactivated`: sin este consumer, reactivar un usuario en Auth
  // (`UserReactivatedIntegrationEvent`) nunca revertía las tres proyecciones que la desactivación
  // dejó en `IsActive=false` — el usuario quedaba fail-closed en Communication y, si era de portal,
  // su `CustomerPortalAccount` seguía inactivo: "portal activo" en Auth pero NO chateable en el CRM
  // (gap medido en vivo: 1 sola cuenta de portal, atascada en false tras un deactivate→reactivate).
  // El evento no transporta permisos, así que solo se re-activan las filas (que ya existían).
  register('auth.user.reactivated.v1', async (env) => {
    const userId = getString(env.payload, 'userId') ?? getString(env.payload, 'UserId');
    if (!userId) return;
    const at = statusChangedAt(env);
    await deps.userPermissions.markActive(userId, new Date(), at);
    await deps.userDirectory.markActive(userId, at);
    await deps.customerPortalAccounts.markActiveByUserId(userId, at);
    invalidatePermissionCache(userId);
  });

  /**
   * Cachea rol -> permisos, y nada mas. **No** recompone la union de permisos de los usuarios del rol.
   *
   * Antes lo hacia, y eso RESUCITABA los denies por usuario: la capa de denies vive solo en Auth, asi
   * que una union armada con los permisos cacheados de los roles le devolvia al usuario justo el
   * permiso que un administrador le habia quitado. Es el mismo bug (G3 del plan) que se cerro en los
   * 24 consumers equivalentes de .NET en la fase A2; este, en Node, habia quedado afuera.
   *
   * Hoy Auth publica `UserRolesChangedIntegrationEvent` por CADA titular del rol, con sus codigos ya
   * efectivos (roles menos denies) y su `perm_v` subido — lo aplica el handler de
   * `auth.user.roles_changed.v1` de mas arriba. La proyeccion de rol se conserva porque el gate de
   * modulo y el diagnostico la usan.
   */
  register('auth.role.permissions_changed.v1', async (env) => {
    const roleId = getString(env.payload, 'roleId') ?? getString(env.payload, 'RoleId');
    const roleName = getString(env.payload, 'roleName') ?? getString(env.payload, 'RoleName');
    if (!roleId || !roleName) return;
    const permissionCodes = getStringArray(env.payload, 'permissionCodes', 'PermissionCodes');
    const permissionsVersion = getNumber(env.payload, 'permissionsVersion', 'PermissionsVersion') ?? 1;

    await deps.rolePermissions.upsert({
      roleId,
      tenantId: env.tenantId,
      roleName,
      permissionCodes,
      permissionsVersion,
    });

    // Avisar si, ademas de cachear el rol, hay titulares conectados: el fan-out por titular de Auth
    // llega por su propio evento, y este aviso solo les dice que vuelvan a pedir el bootstrap.
    const affectedUsers = await deps.userPermissions.findActiveByTenantAndRoleId(env.tenantId, roleId);
    for (const user of affectedUsers) {
      announceUserAccessChanged(user.tenantId, user.userId, null);
    }
  });
}

/** Fecha del aviso para ordenar activar/desactivar; sin fecha valida se aplica como antes. */
function statusChangedAt(env: IncomingEnvelope): Date | undefined {
  const at = new Date(env.occurredOnUtc);
  return Number.isNaN(at.getTime()) ? undefined : at;
}

function getString(source: Record<string, unknown>, key: string): string | undefined {
  const value = source[key];
  return typeof value === 'string' ? value : undefined;
}

function getNumber(source: Record<string, unknown>, ...keys: string[]): number | undefined {
  for (const key of keys) {
    const value = source[key];
    if (typeof value === 'number') return value;
    if (typeof value === 'string') {
      const parsed = Number.parseInt(value, 10);
      if (Number.isFinite(parsed)) return parsed;
    }
  }
  return undefined;
}

function getStringArray(
  source: Record<string, unknown>,
  ...keys: string[]
): readonly string[] {
  for (const k of keys) {
    const v = source[k];
    if (Array.isArray(v)) return v.filter((x: unknown): x is string => typeof x === 'string');
    if (typeof v === 'string' && v.length > 0) return v.split(' ').filter(Boolean);
  }
  return [];
}
