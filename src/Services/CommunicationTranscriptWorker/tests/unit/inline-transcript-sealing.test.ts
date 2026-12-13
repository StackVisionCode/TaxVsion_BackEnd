import { createDecipheriv, randomBytes } from "node:crypto";
import { describe, expect, it } from "vitest";
import { inlineTranscriptFields } from "../../src/transcript/inline-transcript-sealing.js";

// F3-01 (D-66): el texto de la nota de voz sale cifrado hacia RabbitMQ (mismo formato que abre Communication).
function open(sealed: string, key: Buffer): string {
  const raw = Buffer.from(sealed.slice("tv1:".length), "base64");
  const decipher = createDecipheriv("aes-256-gcm", key, raw.subarray(0, 12));
  decipher.setAuthTag(raw.subarray(12, 28));
  return Buffer.concat([
    decipher.update(raw.subarray(28)),
    decipher.final(),
  ]).toString("utf8");
}

describe("inline transcript sealing", () => {
  it("sends only the sealed text when the key is set", () => {
    const key = randomBytes(32);

    const fields = inlineTranscriptFields(
      "Please send the W-2.",
      key.toString("base64"),
    );

    expect(fields).not.toHaveProperty("transcriptText");
    expect(fields.transcriptTextCipher?.startsWith("tv1:")).toBe(true);
    expect(JSON.stringify(fields)).not.toContain("W-2");
    expect(open(fields.transcriptTextCipher ?? "", key)).toBe(
      "Please send the W-2.",
    );
  });

  it("keeps the plain text when no key is set", () => {
    expect(inlineTranscriptFields("hello", undefined)).toEqual({
      transcriptText: "hello",
    });
  });

  it("rejects a key that is not 32 bytes", () => {
    expect(() =>
      inlineTranscriptFields("x", Buffer.from("short").toString("base64")),
    ).toThrow();
  });
});
