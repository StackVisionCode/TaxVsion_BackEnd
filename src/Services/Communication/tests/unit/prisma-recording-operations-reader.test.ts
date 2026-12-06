import { describe, expect, it } from 'vitest';
import type { PrismaClient } from '@prisma/client';
import { PrismaRecordingOperationsReader } from '../../src/infrastructure/persistence/prisma-recording-operations-reader.js';

// Columnas que nunca deben leerse para la consola: quién pidió, pistas (nombres) y archivos.
const FORBIDDEN = ['RequestedByUserId', 'TracksManifestJson', 'RecordingFileId', 'ComposedFileId', 'TxtFileId', 'JsonFileId', 'Language', 'Model'];

function stubPrisma(selects: Record<string, unknown>[]): PrismaClient {
  const table = {
    count: async () => 0,
    findMany: async (args: { select?: Record<string, unknown> }) => {
      selects.push(args.select ?? {});
      return [];
    },
  };
  return { recordingSession: table, transcriptArtifact: table } as unknown as PrismaClient;
}

describe('PrismaRecordingOperationsReader', () => {
  it('reads only metadata columns in every list', async () => {
    const selects: Record<string, unknown>[] = [];
    const reader = new PrismaRecordingOperationsReader(stubPrisma(selects));
    const page = { skip: 0, take: 10 };

    await reader.listComposingBefore(new Date(), page);
    await reader.listFailedRecordings(page);
    await reader.listTracksUnpurgedBefore(new Date(), page);
    await reader.listFailedTranscripts(page);

    expect(selects).toHaveLength(4);
    for (const select of selects) {
      // Sin select explícito se leería la fila entera.
      expect(Object.keys(select).length).toBeGreaterThan(0);
      expect(Object.keys(select).filter((key) => FORBIDDEN.includes(key))).toEqual([]);
    }
  });
});
