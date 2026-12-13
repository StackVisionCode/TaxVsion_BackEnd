import { createCipheriv, createDecipheriv, randomBytes } from 'node:crypto';

/**
 * F3-01 (D-66): cifra el texto de las notas de voz (AES-256-GCM). La clave la comparten Communication y su worker
 * de transcripción (COMMUNICATION_TRANSCRIPT_TEXT_KEY, 32 bytes en base64). Formato: `tv1:` + base64(iv|tag|cifrado).
 */
export interface TranscriptTextCipher {
  seal(text: string): string;
  open(sealed: string): string;
}

export const SEALED_TRANSCRIPT_PREFIX = 'tv1:';
const IV_BYTES = 12;
const TAG_BYTES = 16;

export function isSealedTranscript(value: string): boolean {
  return value.startsWith(SEALED_TRANSCRIPT_PREFIX);
}

export function createTranscriptTextCipher(base64Key: string): TranscriptTextCipher {
  const key = Buffer.from(base64Key, 'base64');
  if (key.length !== 32) throw new Error('COMMUNICATION_TRANSCRIPT_TEXT_KEY must be 32 bytes in base64.');
  return {
    seal(text) {
      const iv = randomBytes(IV_BYTES);
      const cipher = createCipheriv('aes-256-gcm', key, iv);
      const body = Buffer.concat([cipher.update(text, 'utf8'), cipher.final()]);
      return SEALED_TRANSCRIPT_PREFIX + Buffer.concat([iv, cipher.getAuthTag(), body]).toString('base64');
    },
    open(sealed) {
      if (!isSealedTranscript(sealed)) throw new Error('The transcript text is not sealed.');
      const raw = Buffer.from(sealed.slice(SEALED_TRANSCRIPT_PREFIX.length), 'base64');
      if (raw.length < IV_BYTES + TAG_BYTES) throw new Error('The sealed transcript text is too short.');
      const decipher = createDecipheriv('aes-256-gcm', key, raw.subarray(0, IV_BYTES));
      decipher.setAuthTag(raw.subarray(IV_BYTES, IV_BYTES + TAG_BYTES));
      return Buffer.concat([decipher.update(raw.subarray(IV_BYTES + TAG_BYTES)), decipher.final()]).toString(
        'utf8',
      );
    },
  };
}
