/**
 * Puerto de solo lectura contra CloudStorage — Fase Backend 8.
 * `null` cuando CloudStorage devuelve 404 (file eliminado o nunca existio); el
 * caller distingue esto de un error transitorio de red/auth (que se propaga
 * como excepcion, no como `null`).
 */
export interface CloudStorageFileMetadata {
  readonly fileId: string;
  readonly sizeBytes: number;
  readonly mimeType: string | null;
  readonly originalName: string | null;
  /** Estado REAL del archivo en CloudStorage (FileStatus como string: 'Available', 'PendingScan', …).
   * Fuente autoritativa del escaneo — permite sanar el AttachmentTracking sin depender del evento. */
  readonly status: string | null;
  /** CG-07: el archivo está en legal hold (CloudStorage solo se lo dice a un servicio). */
  readonly legalHeld?: boolean;
}

export interface CloudStorageMetadataClient {
  getMetadata(tenantId: string, fileId: string): Promise<CloudStorageFileMetadata | null>;
}
