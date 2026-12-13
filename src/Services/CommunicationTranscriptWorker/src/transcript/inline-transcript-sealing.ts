import { createCipheriv, randomBytes } from "node:crypto";

/**
 * F3-01 (D-66): el texto de la nota de voz viaja cifrado (AES-256-GCM, `tv1:` + base64(iv|tag|cifrado)), con la
 * clave que comparte con Communication. Sin clave sale en claro, como antes.
 */
export function inlineTranscriptFields(
  text: string,
  base64Key: string | undefined,
): { transcriptText?: string; transcriptTextCipher?: string } {
  if (!base64Key) return { transcriptText: text };
  const key = Buffer.from(base64Key, "base64");
  if (key.length !== 32)
    throw new Error(
      "COMMUNICATION_TRANSCRIPT_TEXT_KEY must be 32 bytes in base64.",
    );
  const iv = randomBytes(12);
  const cipher = createCipheriv("aes-256-gcm", key, iv);
  const body = Buffer.concat([cipher.update(text, "utf8"), cipher.final()]);
  return {
    transcriptTextCipher:
      "tv1:" +
      Buffer.concat([iv, cipher.getAuthTag(), body]).toString("base64"),
  };
}
