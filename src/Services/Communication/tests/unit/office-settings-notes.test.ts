import { describe, expect, it } from 'vitest';
import { randomUUID } from 'node:crypto';
import { PlatformCommunicationSettings } from '../../src/domain/settings/platform-communication-settings.js';
import { TenantCommunicationConstraints } from '../../src/domain/settings/tenant-communication-constraints.js';
import type { TenantCommunicationSettings } from '../../src/domain/settings/tenant-communication-settings.js';
import { getSettingsOverview, type TenantSettingsDeps } from '../../src/application/use-cases/settings-use-cases.js';
import { getTenantConstraints } from '../../src/application/use-cases/tenant-constraints-use-cases.js';
import { FakeEffectiveSettingsResolver } from '../helpers/fake-effective-settings.js';

const NOTE = 'Internal: pilot office, review in Q3';

function depsWithNote(tenantId: string) {
  const constraints = TenantCommunicationConstraints.empty(tenantId);
  const updated = constraints.update({ maxMeetingParticipants: 5, notes: NOTE }, { userId: randomUUID() });
  if (!updated.isSuccess) throw new Error(updated.error.message);
  const settings = new Map<string, TenantCommunicationSettings>();
  return {
    tenantSettings: {
      findByTenantId: async (id: string) => settings.get(id) ?? null,
      save: async (s: TenantCommunicationSettings) => void settings.set(s.tenantId, s),
      listTenantsWithContent: async () => [],
    },
    limits: { findByTenantId: async () => null, upsert: async () => {}, markSuspended: async () => {} },
    tenantConstraints: { findByTenantId: async () => constraints, save: async () => {} },
    platformSettings: { get: async () => PlatformCommunicationSettings.defaults(), save: async () => {} },
    effectiveSettings: new FakeEffectiveSettingsResolver(),
  };
}

describe('office settings notes', () => {
  it('office settings response does not include constraints notes', async () => {
    const tenantId = randomUUID();
    const overview = await getSettingsOverview(tenantId, depsWithNote(tenantId) as unknown as TenantSettingsDeps);

    expect(overview.constraints?.maxMeetingParticipants).toBe(5);
    expect(overview.constraints).not.toHaveProperty('notes');
    expect(JSON.stringify(overview)).not.toContain(NOTE);
  });

  it('platform constraints response keeps the notes', async () => {
    const tenantId = randomUUID();
    const view = await getTenantConstraints(tenantId, depsWithNote(tenantId));

    expect(view.constraints.notes).toBe(NOTE);
  });
});
