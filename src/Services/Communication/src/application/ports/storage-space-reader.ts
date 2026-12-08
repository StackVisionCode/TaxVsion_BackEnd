export interface OfficeStorageSpace {
  readonly availableBytes: number;
  readonly isSuspended: boolean;
}

/** Espacio libre de la oficina en CloudStorage. */
export interface StorageSpaceReader {
  /** `null` si CloudStorage no contestó o la oficina aún no tiene cuota: la grabación no depende de eso. */
  read(tenantId: string): Promise<OfficeStorageSpace | null>;
}
