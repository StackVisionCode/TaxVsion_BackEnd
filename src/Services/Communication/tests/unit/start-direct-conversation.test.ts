import { describe, expect, it } from 'vitest';
import { randomUUID } from 'node:crypto';
import { startDirectConversation } from '../../src/application/use-cases/start-direct-conversation.js';
import type { Conversation } from '../../src/domain/conversations/conversation.js';
import type { ConversationRepository } from '../../src/application/ports/conversation-repository.js';
import type { IdempotencyStore, IdempotencyReservation } from '../../src/application/ports/idempotency-store.js';
import type { IntegrationEventPublisher } from '../../src/application/ports/integration-event-publisher.js';
import type { IntegrationEvent } from '../../src/contracts/events/integration-event.js';
import type {
  TenantSettingsProvider,
  TenantCommunicationSettingsSnapshot,
} from '../../src/application/ports/tenant-settings-provider.js';
import type {
  CustomerPortalAccountRepository,
  CustomerPortalAccountSnapshot,
} from '../../src/application/ports/customer-portal-account-repository.js';
import type {
  CustomerPreparerAssignmentRepository,
  CustomerPreparerAssignmentSnapshot,
} from '../../src/application/ports/customer-preparer-assignment-repository.js';
import type { CustomerAssignmentProjectionRepository } from '../../src/application/ports/customer-assignment-projection-repository.js';
import type { UserPermissionsProjectionRepository } from '../../src/application/ports/user-permissions-projection-repository.js';
import { defined } from '../helpers/defined.js';

/**
 * Fase B6 (auditoria del plan de chat tipado) — el propio MD marca el test de
 * "gate en false -> comportamiento identico al actual sin importar si hay o
 * no asignacion" como *el test mas importante del track*, porque es la unica
 * forma de probar objetivamente que la Fase B5 no rompio ningun tenant
 * existente. Antes de esta fase, `start-direct-conversation.ts` (el archivo
 * mas modificado de todo el track — isPrimaryPreparer + el gate viven ahi)
 * no tenia NINGUN archivo de test propio.
 *
 * P2.5 — el gate cambio de 1:1 (solo el primary) a M:N (CUALQUIER staff
 * asignado, via CustomerAssignmentProjection). isPrimaryPreparer sigue siendo
 * 1:1 (CustomerPreparerAssignment) solo para marcar al participante.
 */

function u(): string {
  return randomUUID();
}

class FakeConversationRepository implements ConversationRepository {
  saved: Conversation[] = [];

  async save(conversation: Conversation): Promise<void> {
    this.saved.push(conversation);
  }
  async findById(): Promise<Conversation | null> {
    return null;
  }
  async findByUniquenessKey(): Promise<Conversation | null> {
    return null;
  }
  async listForUser() {
    return [];
  }
  async countUnreadByKind(): Promise<{ Direct: number; Group: number; Support: number; Meeting: number }> {
    return { Direct: 0, Group: 0, Support: 0, Meeting: 0 };
  }
  async countForUser(): Promise<number> {
    return 0;
  }
  async listMessages() {
    return [];
  }
  async countUnreadForUser(): Promise<number> {
    return 0;
  }
}

class FakeIdempotencyStore implements IdempotencyStore {
  async tryReserve<T>(): Promise<IdempotencyReservation<T>> {
    return { status: 'fresh', token: u() };
  }
  async commit(): Promise<void> {}
  async release(): Promise<void> {}
}

class FakeIntegrationEventPublisher implements IntegrationEventPublisher {
  readonly published: IntegrationEvent[] = [];
  async enqueue(event: IntegrationEvent): Promise<void> {
    this.published.push(event);
  }
}

function fakeSettings(overrides: Partial<TenantCommunicationSettingsSnapshot> = {}): TenantSettingsProvider {
  return {
    async get(tenantId: string): Promise<TenantCommunicationSettingsSnapshot> {
      return {
        tenantId,
        chatEnabled: true,
        employeeToEmployeeChatEnabled: true,
        restrictCustomerChatToAssignedPreparer: false,
        screenshotsEnabled: true,
        ...overrides,
      };
    },
  };
}

function fakePortalAccounts(byUserId: Record<string, CustomerPortalAccountSnapshot>): CustomerPortalAccountRepository {
  return {
    async upsert(): Promise<void> {},
    async markInactiveByUserId(): Promise<void> {},
    async markActiveByUserId(): Promise<void> {},
    async findActiveByCustomerId(): Promise<CustomerPortalAccountSnapshot | null> {
      return null;
    },
    async findActiveByCustomerIds(): Promise<CustomerPortalAccountSnapshot[]> {
      return [];
    },
    async findActiveByUserId(userId: string): Promise<CustomerPortalAccountSnapshot | null> {
      return byUserId[userId] ?? null;
    },
  };
}

function fakeAssignments(byCustomerId: Record<string, CustomerPreparerAssignmentSnapshot>): CustomerPreparerAssignmentRepository {
  return {
    async assign(): Promise<void> {},
    async unassign(): Promise<void> {},
    async findByCustomerId(_tenantId: string, customerId: string): Promise<CustomerPreparerAssignmentSnapshot | null> {
      return byCustomerId[customerId] ?? null;
    },
  };
}

/** Proyeccion M:N (P2.5): customerId -> lista de userIds asignados (fuente del gate). */
function fakeMnAssignments(byCustomerId: Record<string, string[]>): CustomerAssignmentProjectionRepository {
  return {
    async getVersion(): Promise<Date | null> {
      return null;
    },
    async replace(): Promise<void> {},
    async isAssigned(_tenantId: string, customerId: string, userId: string): Promise<boolean> {
      return (byCustomerId[customerId] ?? []).includes(userId);
    },
    async getAssignedCustomerIds(_tenantId: string, userId: string): Promise<string[]> {
      return Object.entries(byCustomerId)
        .filter(([, users]) => users.includes(userId))
        .map(([customerId]) => customerId);
    },
    async getAssignedUserIds(_tenantId: string, customerId: string): Promise<string[]> {
      return byCustomerId[customerId] ?? [];
    },
  };
}

/** Permisos por usuario (proyeccion local); solo findByUserId lo usa el gate. */
function fakeUserPermissions(byUserId: Record<string, string[]> = {}): UserPermissionsProjectionRepository {
  return {
    async findByUserId(userId: string) {
      const permissions = byUserId[userId];
      if (!permissions) return null;
      return {
        userId,
        tenantId: 'tenant-1',
        permissions,
        permissionVersion: 1,
        roleIds: [],
        actorType: 'TenantAdmin',
        isActive: true,
        updatedAtUtc: new Date(),
      };
    },
  } as unknown as UserPermissionsProjectionRepository;
}

function baseCommand(overrides: {
  tenantId: string;
  initiatorUserId: string;
  initiatorActorType: string;
  recipientUserId: string;
  recipientActorType: string;
}) {
  return {
    tenantId: overrides.tenantId,
    correlationId: u(),
    clientKey: u(),
    initiator: { userId: overrides.initiatorUserId, displayName: 'Initiator', actorType: overrides.initiatorActorType },
    recipient: { userId: overrides.recipientUserId, displayName: 'Recipient', actorType: overrides.recipientActorType },
  };
}

describe('startDirectConversation — regla dura B0/B5: gate en false no cambia el comportamiento actual', () => {
  it('permite un chat cliente-empleado aunque el empleado NO este asignado, con el setting en su default (false)', async () => {
    const tenantId = u();
    const customerId = u();
    const customerUserId = u();
    const employeeUserId = u();
    const someOtherPreparerUserId = u();

    const conversations = new FakeConversationRepository();
    const deps = {
      conversations,
      idempotency: new FakeIdempotencyStore(),
      publisher: new FakeIntegrationEventPublisher(),
      settings: fakeSettings({ restrictCustomerChatToAssignedPreparer: false }),
      customerPortalAccounts: fakePortalAccounts({
        [customerUserId]: { customerId, tenantId, userId: customerUserId, isActive: true },
      }),
      // El cliente SI tiene asignado a otro empleado, pero el gate esta en false: no debe importar.
      customerPreparerAssignments: fakeAssignments({
        [customerId]: { customerId, tenantId, preparerUserId: someOtherPreparerUserId, assignedAtUtc: new Date() },
      }),
      customerAssignments: fakeMnAssignments({ [customerId]: [someOtherPreparerUserId] }),
      userPermissions: fakeUserPermissions(),
    };

    const result = await startDirectConversation(
      baseCommand({
        tenantId,
        initiatorUserId: customerUserId,
        initiatorActorType: 'CustomerPortal',
        recipientUserId: employeeUserId,
        recipientActorType: 'TenantEmployee',
      }),
      deps,
    );

    expect(result.isSuccess).toBe(true);
    expect(conversations.saved).toHaveLength(1);
  });

  it('permite un chat cliente-empleado cuando el cliente no tiene NINGUNA asignacion todavia, con el setting en false', async () => {
    const tenantId = u();
    const customerId = u();
    const customerUserId = u();
    const employeeUserId = u();

    const conversations = new FakeConversationRepository();
    const deps = {
      conversations,
      idempotency: new FakeIdempotencyStore(),
      publisher: new FakeIntegrationEventPublisher(),
      settings: fakeSettings({ restrictCustomerChatToAssignedPreparer: false }),
      customerPortalAccounts: fakePortalAccounts({
        [customerUserId]: { customerId, tenantId, userId: customerUserId, isActive: true },
      }),
      customerPreparerAssignments: fakeAssignments({}),
      customerAssignments: fakeMnAssignments({}),
      userPermissions: fakeUserPermissions(),
    };

    const result = await startDirectConversation(
      baseCommand({
        tenantId,
        initiatorUserId: customerUserId,
        initiatorActorType: 'CustomerPortal',
        recipientUserId: employeeUserId,
        recipientActorType: 'TenantEmployee',
      }),
      deps,
    );

    expect(result.isSuccess).toBe(true);
  });
});

describe('startDirectConversation — gate activo (restrictCustomerChatToAssignedPreparer=true), modelo M:N', () => {
  it('rechaza el chat si el empleado NO esta asignado al cliente', async () => {
    const tenantId = u();
    const customerId = u();
    const customerUserId = u();
    const wrongEmployeeUserId = u();
    const realPreparerUserId = u();

    const deps = {
      conversations: new FakeConversationRepository(),
      idempotency: new FakeIdempotencyStore(),
      publisher: new FakeIntegrationEventPublisher(),
      settings: fakeSettings({ restrictCustomerChatToAssignedPreparer: true }),
      customerPortalAccounts: fakePortalAccounts({
        [customerUserId]: { customerId, tenantId, userId: customerUserId, isActive: true },
      }),
      customerPreparerAssignments: fakeAssignments({
        [customerId]: { customerId, tenantId, preparerUserId: realPreparerUserId, assignedAtUtc: new Date() },
      }),
      customerAssignments: fakeMnAssignments({ [customerId]: [realPreparerUserId] }),
      userPermissions: fakeUserPermissions(),
    };

    const result = await startDirectConversation(
      baseCommand({
        tenantId,
        initiatorUserId: customerUserId,
        initiatorActorType: 'CustomerPortal',
        recipientUserId: wrongEmployeeUserId,
        recipientActorType: 'TenantEmployee',
      }),
      deps,
    );

    expect(result.isSuccess).toBe(false);
    if (!result.isSuccess) {
      expect(result.error.code).toBe('Chat.NotAssignedPreparer');
    }
  });

  it('rechaza el chat si el cliente no tiene ninguna asignacion', async () => {
    const tenantId = u();
    const customerId = u();
    const customerUserId = u();
    const employeeUserId = u();

    const deps = {
      conversations: new FakeConversationRepository(),
      idempotency: new FakeIdempotencyStore(),
      publisher: new FakeIntegrationEventPublisher(),
      settings: fakeSettings({ restrictCustomerChatToAssignedPreparer: true }),
      customerPortalAccounts: fakePortalAccounts({
        [customerUserId]: { customerId, tenantId, userId: customerUserId, isActive: true },
      }),
      customerPreparerAssignments: fakeAssignments({}),
      customerAssignments: fakeMnAssignments({}),
      userPermissions: fakeUserPermissions(),
    };

    const result = await startDirectConversation(
      baseCommand({
        tenantId,
        initiatorUserId: customerUserId,
        initiatorActorType: 'CustomerPortal',
        recipientUserId: employeeUserId,
        recipientActorType: 'TenantEmployee',
      }),
      deps,
    );

    expect(result.isSuccess).toBe(false);
    if (!result.isSuccess) {
      expect(result.error.code).toBe('Chat.NotAssignedPreparer');
    }
  });

  it('permite el chat cuando el destinatario es el preparador primario (esta en el set M:N) y marca isPrimaryPreparer=true', async () => {
    const tenantId = u();
    const customerId = u();
    const customerUserId = u();
    const preparerUserId = u();

    const conversations = new FakeConversationRepository();
    const deps = {
      conversations,
      idempotency: new FakeIdempotencyStore(),
      publisher: new FakeIntegrationEventPublisher(),
      settings: fakeSettings({ restrictCustomerChatToAssignedPreparer: true }),
      customerPortalAccounts: fakePortalAccounts({
        [customerUserId]: { customerId, tenantId, userId: customerUserId, isActive: true },
      }),
      customerPreparerAssignments: fakeAssignments({
        [customerId]: { customerId, tenantId, preparerUserId, assignedAtUtc: new Date() },
      }),
      customerAssignments: fakeMnAssignments({ [customerId]: [preparerUserId] }),
      userPermissions: fakeUserPermissions(),
    };

    const result = await startDirectConversation(
      baseCommand({
        tenantId,
        initiatorUserId: customerUserId,
        initiatorActorType: 'CustomerPortal',
        recipientUserId: preparerUserId,
        recipientActorType: 'TenantEmployee',
      }),
      deps,
    );

    expect(result.isSuccess).toBe(true);
    expect(conversations.saved).toHaveLength(1);
    const snapshot = defined(conversations.saved[0]).toSnapshot();
    const recipientParticipant = snapshot.participants.find((p) => p.userId === preparerUserId);
    expect(recipientParticipant?.isPrimaryPreparer).toBe(true);
  });

  it('permite el chat a un staff asignado que NO es el primary (comportamiento M:N nuevo), con isPrimaryPreparer=false', async () => {
    const tenantId = u();
    const customerId = u();
    const customerUserId = u();
    const primaryPreparerUserId = u();
    const assignedNonPrimaryUserId = u();

    const conversations = new FakeConversationRepository();
    const deps = {
      conversations,
      idempotency: new FakeIdempotencyStore(),
      publisher: new FakeIntegrationEventPublisher(),
      settings: fakeSettings({ restrictCustomerChatToAssignedPreparer: true }),
      customerPortalAccounts: fakePortalAccounts({
        [customerUserId]: { customerId, tenantId, userId: customerUserId, isActive: true },
      }),
      // El primary (1:1) es otro; el destinatario es un asignado adicional del set M:N.
      customerPreparerAssignments: fakeAssignments({
        [customerId]: { customerId, tenantId, preparerUserId: primaryPreparerUserId, assignedAtUtc: new Date() },
      }),
      customerAssignments: fakeMnAssignments({
        [customerId]: [primaryPreparerUserId, assignedNonPrimaryUserId],
      }),
      userPermissions: fakeUserPermissions(),
    };

    const result = await startDirectConversation(
      baseCommand({
        tenantId,
        initiatorUserId: customerUserId,
        initiatorActorType: 'CustomerPortal',
        recipientUserId: assignedNonPrimaryUserId,
        recipientActorType: 'TenantEmployee',
      }),
      deps,
    );

    expect(result.isSuccess).toBe(true);
    const snapshot = defined(conversations.saved[0]).toSnapshot();
    const recipientParticipant = snapshot.participants.find((p) => p.userId === assignedNonPrimaryUserId);
    expect(recipientParticipant?.isPrimaryPreparer).toBe(false);
  });
});

describe('startDirectConversation — isPrimaryPreparer end-to-end (independiente del gate)', () => {
  it('resuelve isPrimaryPreparer=true a partir de la asignacion real, con el gate en false', async () => {
    const tenantId = u();
    const customerId = u();
    const customerUserId = u();
    const preparerUserId = u();

    const conversations = new FakeConversationRepository();
    const deps = {
      conversations,
      idempotency: new FakeIdempotencyStore(),
      publisher: new FakeIntegrationEventPublisher(),
      settings: fakeSettings({ restrictCustomerChatToAssignedPreparer: false }),
      customerPortalAccounts: fakePortalAccounts({
        [customerUserId]: { customerId, tenantId, userId: customerUserId, isActive: true },
      }),
      customerPreparerAssignments: fakeAssignments({
        [customerId]: { customerId, tenantId, preparerUserId, assignedAtUtc: new Date() },
      }),
      customerAssignments: fakeMnAssignments({}),
      userPermissions: fakeUserPermissions(),
    };

    const result = await startDirectConversation(
      baseCommand({
        tenantId,
        initiatorUserId: customerUserId,
        initiatorActorType: 'CustomerPortal',
        recipientUserId: preparerUserId,
        recipientActorType: 'TenantEmployee',
      }),
      deps,
    );

    expect(result.isSuccess).toBe(true);
    const snapshot = defined(conversations.saved[0]).toSnapshot();
    const recipientParticipant = snapshot.participants.find((p) => p.userId === preparerUserId);
    expect(recipientParticipant?.isPrimaryPreparer).toBe(true);
  });

  it('resuelve isPrimaryPreparer=false cuando ninguno de los dos lados es CustomerPortal', async () => {
    const tenantId = u();
    const employeeAUserId = u();
    const employeeBUserId = u();

    const conversations = new FakeConversationRepository();
    const deps = {
      conversations,
      idempotency: new FakeIdempotencyStore(),
      publisher: new FakeIntegrationEventPublisher(),
      settings: fakeSettings({ restrictCustomerChatToAssignedPreparer: false, employeeToEmployeeChatEnabled: true }),
      customerPortalAccounts: fakePortalAccounts({}),
      customerPreparerAssignments: fakeAssignments({}),
      customerAssignments: fakeMnAssignments({}),
      userPermissions: fakeUserPermissions(),
    };

    const result = await startDirectConversation(
      baseCommand({
        tenantId,
        initiatorUserId: employeeAUserId,
        initiatorActorType: 'TenantEmployee',
        recipientUserId: employeeBUserId,
        recipientActorType: 'TenantEmployee',
      }),
      deps,
    );

    expect(result.isSuccess).toBe(true);
    const snapshot = defined(conversations.saved[0]).toSnapshot();
    const recipientParticipant = snapshot.participants.find((p) => p.userId === employeeBUserId);
    expect(recipientParticipant?.isPrimaryPreparer).toBe(false);
  });
});

describe('startDirectConversation — flag GLOBAL de despliegue (assignmentVisibilityEnabled=true, tenant setting OFF)', () => {
  it('rechaza el chat cliente↔staff no asignado aunque el tenant NO tenga restrictCustomerChatToAssignedPreparer', async () => {
    const tenantId = u();
    const customerId = u();
    const customerUserId = u();
    const wrongEmployeeUserId = u();
    const realPreparerUserId = u();

    const deps = {
      conversations: new FakeConversationRepository(),
      idempotency: new FakeIdempotencyStore(),
      publisher: new FakeIntegrationEventPublisher(),
      // Setting por-tenant OFF, pero el flag global ON → el gate igual aplica.
      settings: fakeSettings({ restrictCustomerChatToAssignedPreparer: false }),
      customerPortalAccounts: fakePortalAccounts({
        [customerUserId]: { customerId, tenantId, userId: customerUserId, isActive: true },
      }),
      customerPreparerAssignments: fakeAssignments({
        [customerId]: { customerId, tenantId, preparerUserId: realPreparerUserId, assignedAtUtc: new Date() },
      }),
      customerAssignments: fakeMnAssignments({ [customerId]: [realPreparerUserId] }),
      userPermissions: fakeUserPermissions(),
      assignmentVisibilityEnabled: true,
    };

    const result = await startDirectConversation(
      baseCommand({
        tenantId,
        initiatorUserId: customerUserId,
        initiatorActorType: 'CustomerPortal',
        recipientUserId: wrongEmployeeUserId,
        recipientActorType: 'TenantEmployee',
      }),
      deps,
    );

    expect(result.isSuccess).toBe(false);
    if (!result.isSuccess) {
      expect(result.error.code).toBe('Chat.NotAssignedPreparer');
    }
  });
});

describe('startDirectConversation — quien ve a todos los clientes pasa el gate (flag global ON)', () => {
  async function startWithUnassignedCustomer(staffUserId: string, staffActorType: string, permissions: string[]) {
    const tenantId = u();
    const customerId = u();
    const customerUserId = u();
    const deps = {
      conversations: new FakeConversationRepository(),
      idempotency: new FakeIdempotencyStore(),
      publisher: new FakeIntegrationEventPublisher(),
      settings: fakeSettings(),
      customerPortalAccounts: fakePortalAccounts({
        [customerUserId]: { customerId, tenantId, userId: customerUserId, isActive: true },
      }),
      customerPreparerAssignments: fakeAssignments({}),
      customerAssignments: fakeMnAssignments({}),
      userPermissions: fakeUserPermissions({ [staffUserId]: permissions }),
      assignmentVisibilityEnabled: true,
    };
    return startDirectConversation(
      baseCommand({
        tenantId,
        initiatorUserId: staffUserId,
        initiatorActorType: staffActorType,
        recipientUserId: customerUserId,
        recipientActorType: 'CustomerPortal',
      }),
      deps,
    );
  }

  it('permite al admin con customers.view_all escribirle a un cliente sin asignar', async () => {
    const result = await startWithUnassignedCustomer(u(), 'TenantAdmin', ['customers.view_all']);

    expect(result.isSuccess).toBe(true);
  });

  it('permite al PlatformAdmin aunque no tenga el permiso en la proyeccion', async () => {
    const result = await startWithUnassignedCustomer(u(), 'PlatformAdmin', []);

    expect(result.isSuccess).toBe(true);
  });

  it('sigue rechazando al empleado sin customers.view_all que no esta asignado', async () => {
    const result = await startWithUnassignedCustomer(u(), 'TenantEmployee', ['communication.chat.start']);

    expect(result.isSuccess).toBe(false);
    if (!result.isSuccess) {
      expect(result.error.code).toBe('Chat.NotAssignedPreparer');
    }
  });
});

describe('startDirectConversation — un cliente del portal solo habla con la oficina', () => {
  function depsForTwoCustomers(
    tenantId: string,
    first: { userId: string; customerId: string },
    second: { userId: string; customerId: string },
    settingsOverrides: Partial<TenantCommunicationSettingsSnapshot> = {},
  ) {
    return {
      conversations: new FakeConversationRepository(),
      idempotency: new FakeIdempotencyStore(),
      publisher: new FakeIntegrationEventPublisher(),
      settings: fakeSettings(settingsOverrides),
      customerPortalAccounts: fakePortalAccounts({
        [first.userId]: { customerId: first.customerId, tenantId, userId: first.userId, isActive: true },
        [second.userId]: { customerId: second.customerId, tenantId, userId: second.userId, isActive: true },
      }),
      customerPreparerAssignments: fakeAssignments({}),
      customerAssignments: fakeMnAssignments({}),
      userPermissions: fakeUserPermissions(),
    };
  }

  it('rechaza el chat directo entre dos clientes del portal con el gate de asignacion apagado', async () => {
    const tenantId = u();
    const first = { userId: u(), customerId: u() };
    const second = { userId: u(), customerId: u() };

    const result = await startDirectConversation(
      baseCommand({
        tenantId,
        initiatorUserId: first.userId,
        initiatorActorType: 'CustomerPortal',
        recipientUserId: second.userId,
        recipientActorType: 'CustomerPortal',
      }),
      depsForTwoCustomers(tenantId, first, second, { restrictCustomerChatToAssignedPreparer: false }),
    );

    expect(result.isSuccess).toBe(false);
    if (!result.isSuccess) {
      expect(result.error.code).toBe('Chat.CustomerToCustomerNotAllowed');
    }
  });

  it('lo rechaza tambien cuando el cliente se escribe a si mismo desde otra cuenta de portal', async () => {
    const tenantId = u();
    const customerId = u();
    const first = { userId: u(), customerId };
    const second = { userId: u(), customerId };

    const result = await startDirectConversation(
      baseCommand({
        tenantId,
        initiatorUserId: first.userId,
        initiatorActorType: 'CustomerPortal',
        recipientUserId: second.userId,
        recipientActorType: 'CustomerPortal',
      }),
      depsForTwoCustomers(tenantId, first, second),
    );

    expect(result.isSuccess).toBe(false);
    if (!result.isSuccess) {
      expect(result.error.code).toBe('Chat.CustomerToCustomerNotAllowed');
    }
  });

  it('sigue permitiendo el chat cliente-empleado (regresion: la regla no toca el caso legitimo)', async () => {
    const tenantId = u();
    const customerId = u();
    const customerUserId = u();
    const employeeUserId = u();

    const result = await startDirectConversation(
      baseCommand({
        tenantId,
        initiatorUserId: customerUserId,
        initiatorActorType: 'CustomerPortal',
        recipientUserId: employeeUserId,
        recipientActorType: 'TenantEmployee',
      }),
      {
        conversations: new FakeConversationRepository(),
        idempotency: new FakeIdempotencyStore(),
        publisher: new FakeIntegrationEventPublisher(),
        settings: fakeSettings({ restrictCustomerChatToAssignedPreparer: false }),
        customerPortalAccounts: fakePortalAccounts({
          [customerUserId]: { customerId, tenantId, userId: customerUserId, isActive: true },
        }),
        customerPreparerAssignments: fakeAssignments({}),
        customerAssignments: fakeMnAssignments({}),
        userPermissions: fakeUserPermissions(),
      },
    );

    expect(result.isSuccess).toBe(true);
  });
});
