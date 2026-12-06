import type { Channel } from 'amqplib';
import type { TranscriptQueueDepth, TranscriptQueueProbe } from '../../application/ports/recording-operations-reader.js';
import { getRabbitContext } from './rabbit-connection.js';
import { logger } from '../logger/logger.js';

// El canal puede venir cerrado por el broker: cerrar de nuevo no debe romper la respuesta.
async function closeQuietly(channel: Channel | undefined): Promise<void> {
  try {
    await channel?.close();
  } catch {
    // ya cerrado
  }
}

/**
 * V2-F8-L04: profundidad de la cola del worker de transcripción. Declaración pasiva (`checkQueue`) en un
 * canal propio y efímero: si la cola no existe el broker cierra ESE canal (404), nunca el del consumer
 * ni el del outbox. `ready` no cuenta lo que el worker ya tomó, y la cola recibe el fanout entero
 * (el worker descarta lo que no es suyo); los transcripts pendientes reales salen de TranscriptArtifact.
 */
export class RabbitTranscriptQueueProbe implements TranscriptQueueProbe {
  constructor(
    private readonly queue: string,
    private readonly deadLetterQueue: string,
  ) {}

  async inspect(): Promise<TranscriptQueueDepth | null> {
    let channel: Channel | undefined;
    try {
      channel = await getRabbitContext().connection.createChannel();
      // Sin listener, el 'error' del canal cerrado por el broker tumbaría el proceso.
      channel.on('error', () => undefined);
      const main = await channel.checkQueue(this.queue);
      const deadLetterReady = await this.deadLetterCount();
      return { queue: this.queue, ready: main.messageCount, consumers: main.consumerCount, deadLetterReady };
    } catch (err) {
      logger.warn({ err: (err as Error).message, queue: this.queue }, 'transcript queue probe failed');
      return null;
    } finally {
      await closeQuietly(channel);
    }
  }

  // La cola de errores va en su propio canal: si no existe, el 404 no invalida la lectura principal.
  private async deadLetterCount(): Promise<number | null> {
    let channel: Channel | undefined;
    try {
      channel = await getRabbitContext().connection.createChannel();
      channel.on('error', () => undefined);
      return (await channel.checkQueue(this.deadLetterQueue)).messageCount;
    } catch {
      return null;
    } finally {
      await closeQuietly(channel);
    }
  }
}
