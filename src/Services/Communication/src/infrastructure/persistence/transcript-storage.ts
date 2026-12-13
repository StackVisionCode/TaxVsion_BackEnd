import { logger } from '../logger/logger.js';
import { isSealedTranscript, type TranscriptTextCipher } from '../security/transcript-text-cipher.js';

// F3-01 (D-66): la transcripción de la nota de voz se guarda cifrada. Se configura una vez al arrancar.
let storageCipher: TranscriptTextCipher | null = null;

export function configureTranscriptStorage(cipher: TranscriptTextCipher | null): void {
  storageCipher = cipher;
}

export function transcriptStorageCipher(): TranscriptTextCipher | null {
  return storageCipher;
}

/** Lo que va a la columna: cifrado si hay clave. */
export function sealStoredTranscript(text: string | null | undefined): string | null {
  if (text === null || text === undefined) return null;
  return storageCipher ? storageCipher.seal(text) : text;
}

/**
 * Lo que sale de la columna: el texto viejo en claro se lee tal cual. Un cifrado que no abre (sin clave o con otra)
 * queda sin transcripción y se avisa en el log: nunca se entrega el cifrado ni se rompe la conversación entera.
 */
export function openStoredTranscript(stored: string | null): string | null {
  if (stored === null) return null;
  return openStoredText(stored, 'A voice note transcript');
}

/** CG-05: misma clave para el texto anterior de un mensaje editado (MessageEdit.PreviousBody). */
export function sealStoredText(text: string): string {
  return storageCipher ? storageCipher.seal(text) : text;
}

/** Lee un texto guardado con `sealStoredText`: el viejo en claro tal cual; el cifrado que no abre, null. */
export function openStoredText(stored: string, what: string): string | null {
  if (!isSealedTranscript(stored)) return stored;
  try {
    if (storageCipher) return storageCipher.open(stored);
  } catch {
    // Clave equivocada: cae al aviso.
  }
  logger.warn(`${what} could not be decrypted with COMMUNICATION_TRANSCRIPT_TEXT_KEY.`);
  return null;
}
