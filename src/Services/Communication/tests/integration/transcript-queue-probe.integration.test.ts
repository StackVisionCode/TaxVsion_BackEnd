import { afterAll, beforeAll, describe, expect, it } from 'vitest';
import { randomUUID } from 'node:crypto';
import { connectRabbit, disconnectRabbit, getRabbitContext } from '../../src/infrastructure/rabbit/rabbit-connection.js';
import { RabbitTranscriptQueueProbe } from '../../src/infrastructure/rabbit/rabbit-transcript-queue-probe.js';
import { config } from '../../src/infrastructure/config.js';

/** V2-F8-L04 contra el RabbitMQ local: la medición pasiva nunca rompe el canal principal del servicio. */
beforeAll(async () => {
  await connectRabbit();
});

afterAll(async () => {
  await disconnectRabbit();
});

describe('RabbitTranscriptQueueProbe', () => {
  it('reads depth and consumers of the transcript worker queue', async () => {
    const queue = config.rabbitmq.transcriptWorkerQueue;
    const depth = await new RabbitTranscriptQueueProbe(queue, `${queue}.dlq`).inspect();

    expect(depth).not.toBeNull();
    expect(depth?.queue).toBe(queue);
    expect(depth?.ready).toBeGreaterThanOrEqual(0);
    expect(depth?.consumers).toBeGreaterThanOrEqual(0);
  });

  it('a missing queue answers null and leaves the main channel usable', async () => {
    const missing = `missing-${randomUUID()}`;
    const depth = await new RabbitTranscriptQueueProbe(missing, `${missing}.dlq`).inspect();

    expect(depth).toBeNull();
    // El canal del consumer y del outbox sigue vivo.
    const own = await getRabbitContext().channel.checkQueue(config.rabbitmq.queue);
    expect(own.queue).toBe(config.rabbitmq.queue);
  });
});
