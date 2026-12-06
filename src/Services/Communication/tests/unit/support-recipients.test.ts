import { describe, expect, it } from 'vitest';
import type { PrismaClient } from '@prisma/client';
import { PrismaUserPermissionsProjectionRepository } from '../../src/infrastructure/persistence/prisma-user-permissions-projection.js';

// V2-F1-L07 (DV2-13): los avisos de tickets de soporte van a quien tiene el permiso, no a todo operador.
const PLATFORM_TENANT = '8f58a521-4c25-4d91-9f4e-7ad5df14c001';
const AGENT = 'communication.support.agent';

interface Row {
  UserId: string;
  TenantId: string;
  Permissions: string;
  PermVersion: number;
  RoleIds: string;
  ActorType: string;
  IsActive: boolean;
  UpdatedAtUtc: Date;
}

interface Where {
  TenantId?: string;
  IsActive?: boolean;
  ActorType?: string;
  Permissions?: { contains: string };
  OR?: Where[];
}

function matches(row: Row, where: Where): boolean {
  if (where.TenantId !== undefined && row.TenantId !== where.TenantId) return false;
  if (where.IsActive !== undefined && row.IsActive !== where.IsActive) return false;
  if (where.ActorType !== undefined && row.ActorType !== where.ActorType) return false;
  if (where.Permissions && !row.Permissions.includes(where.Permissions.contains)) return false;
  if (where.OR && !where.OR.some((branch) => matches(row, branch))) return false;
  return true;
}

function row(userId: string, permissions: string[], actorType = 'PlatformAdmin'): Row {
  return {
    UserId: userId,
    TenantId: PLATFORM_TENANT,
    Permissions: JSON.stringify(permissions),
    PermVersion: 1,
    RoleIds: '[]',
    ActorType: actorType,
    IsActive: true,
    UpdatedAtUtc: new Date(),
  };
}

function repositoryWith(rows: Row[]) {
  const prisma = {
    userPermissionsProjection: {
      findMany: async ({ where }: { where: Where }) => rows.filter((candidate) => matches(candidate, where)),
    },
  } as unknown as PrismaClient;
  return new PrismaUserPermissionsProjectionRepository(prisma);
}

describe('support recipients', () => {
  it('support recipients exclude operators without the support agent permission', async () => {
    const repository = repositoryWith([row('auditor', ['platform.audit.read'])]);

    const recipients = await repository.findActiveSupportRecipients(PLATFORM_TENANT, AGENT);

    expect(recipients).toEqual([]);
  });

  it('support recipients include agents with the permission', async () => {
    const repository = repositoryWith([row('agent', [AGENT]), row('auditor', ['platform.audit.read'])]);

    const recipients = await repository.findActiveSupportRecipients(PLATFORM_TENANT, AGENT);

    expect(recipients.map((recipient) => recipient.userId)).toEqual(['agent']);
  });
});
