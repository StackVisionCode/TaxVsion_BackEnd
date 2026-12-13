import { afterEach, describe, expect, it } from 'vitest';
import { randomBytes } from 'node:crypto';
import { createTranscriptTextCipher } from '../../src/infrastructure/security/transcript-text-cipher.js';
import {
  configureTranscriptStorage,
  openStoredText,
  sealStoredText,
} from '../../src/infrastructure/persistence/transcript-storage.js';

// CG-05: el texto anterior de un mensaje editado (MessageEdit.PreviousBody) se guarda cifrado.
const key = () => randomBytes(32).toString('base64');

describe('message edit text storage', () => {
  afterEach(() => configureTranscriptStorage(null));

  it('stores the previous text sealed and reads it back', () => {
    configureTranscriptStorage(createTranscriptTextCipher(key()));

    const stored = sealStoredText('My SSN is 123-45-6789');

    expect(stored.startsWith('tv1:')).toBe(true);
    expect(stored).not.toContain('123-45-6789');
    expect(openStoredText(stored, 'message edit')).toBe('My SSN is 123-45-6789');
  });

  it('reads an old row in clear as is', () => {
    configureTranscriptStorage(createTranscriptTextCipher(key()));

    expect(openStoredText('old text in clear', 'message edit')).toBe('old text in clear');
  });

  it('without a key it keeps the text as today', () => {
    expect(sealStoredText('hello')).toBe('hello');
  });

  it('never hands out sealed text it cannot open', () => {
    configureTranscriptStorage(createTranscriptTextCipher(key()));
    const stored = sealStoredText('hidden');

    configureTranscriptStorage(createTranscriptTextCipher(key()));
    expect(openStoredText(stored, 'message edit')).toBeNull();
  });
});
