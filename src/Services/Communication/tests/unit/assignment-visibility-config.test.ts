import { afterEach, describe, expect, it, vi } from 'vitest';

// F0-01 (SP-01): sin la variable, cada empleado ve solo los clientes que tiene asignados.
describe('assignment visibility config', () => {
  const name = 'COMMUNICATION_ASSIGNMENT_VISIBILITY_ENABLED';
  const original = process.env[name];

  afterEach(() => {
    vi.unstubAllEnvs();
    if (original === undefined) delete process.env[name];
    else process.env[name] = original;
    vi.resetModules();
  });

  it('filters by assignment when the variable is missing', async () => {
    // El .env local puede traerla: se borra y se apunta dotenv a un archivo que no existe.
    delete process.env[name];
    vi.stubEnv('DOTENV_CONFIG_PATH', 'tests/fixtures/missing.env');
    vi.resetModules();

    const { config } = await import('../../src/infrastructure/config.js');

    expect(config.assignmentVisibility.enabled).toBe(true);
  });

  it('can still be turned off on purpose', async () => {
    vi.stubEnv('COMMUNICATION_ASSIGNMENT_VISIBILITY_ENABLED', 'false');
    vi.resetModules();

    const { config } = await import('../../src/infrastructure/config.js');

    expect(config.assignmentVisibility.enabled).toBe(false);
  });
});
