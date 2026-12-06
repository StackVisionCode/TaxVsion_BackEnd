import { describe, expect, it } from 'vitest';
import { Prisma } from '@prisma/client';
import {
  TENANT_PURGE_RETAINED,
  TENANT_PURGE_STEPS,
} from '../../src/infrastructure/persistence/prisma-tenant-data-purger.js';

// V2-F5-L11: toda tabla con TenantId se borra en la purga de la oficina o se conserva con motivo.
const models = Prisma.dmmf.datamodel.models;
const withTenant = models.filter((m) => m.fields.some((f) => f.name === 'TenantId')).map((m) => m.name);
const purged = TENANT_PURGE_STEPS.map((s) => s.model as string);
const retained = TENANT_PURGE_RETAINED.map((r) => r.model as string);

describe('TenantPurgeSchemaCoverageTests', () => {
  it('every model with TenantId is purged or retained', () => {
    const missing = withTenant.filter((name) => !purged.includes(name) && !retained.includes(name));
    expect(missing).toEqual([]);
  });

  it('purges and retains only models with TenantId, each once', () => {
    expect([...purged, ...retained].filter((name) => !withTenant.includes(name))).toEqual([]);
    expect(new Set([...purged, ...retained]).size).toBe(purged.length + retained.length);
  });

  it('retained models carry a reason', () => {
    for (const r of TENANT_PURGE_RETAINED) expect(r.reason.length).toBeGreaterThan(10);
  });

  it('deletes children before their parents', () => {
    for (const model of models) {
      for (const field of model.fields) {
        if (field.kind !== 'object' || !field.relationFromFields?.length) continue;
        const child = purged.indexOf(model.name);
        const parent = purged.indexOf(field.type);
        if (child < 0 || parent < 0) continue;
        expect({ child: model.name, before: child < parent }).toEqual({ child: model.name, before: true });
      }
    }
  });
});
