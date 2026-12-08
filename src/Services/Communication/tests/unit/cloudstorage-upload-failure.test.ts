import { describe, expect, it } from 'vitest';
import { cloudStorageUploadFailure } from '../../src/api/http/cloudstorage-upload-failure.js';
import { CloudStorageUploadError } from '../../src/infrastructure/cloudstorage/http-cloudstorage-upload-client.js';

const full = new CloudStorageUploadError(409, 'StorageQuota.Exceeded', 'The tenant storage quota would be exceeded.');

describe('cloudStorageUploadFailure', () => {
  it.each(['CustomerPortal', 'Guest'])('%s never sees the quota reason', (actorType) => {
    const failure = cloudStorageUploadFailure(full, actorType, 'Chat.Attachment.UploadFailed');

    expect(failure.status).toBe(409);
    expect(failure.body.code).toBe('Storage.TemporarilyUnavailable');
    expect(JSON.stringify(failure)).not.toMatch(/quota/i);
  });

  it('the team still sees it', () => {
    expect(cloudStorageUploadFailure(full, 'TenantEmployee', 'x').body.code).toBe('StorageQuota.Exceeded');
  });

  it('other rejections are reflected and a broken dependency is a 502', () => {
    const type = new CloudStorageUploadError(400, 'File.UnsupportedType', 'no');
    expect(cloudStorageUploadFailure(type, 'CustomerPortal', 'x')).toEqual({
      status: 400,
      body: { code: 'File.UnsupportedType', message: 'no' },
    });
    expect(cloudStorageUploadFailure(new CloudStorageUploadError(503, null, 'down'), 'CustomerPortal', 'x')).toEqual({
      status: 502,
      body: { code: 'x', message: 'down' },
    });
  });
});
