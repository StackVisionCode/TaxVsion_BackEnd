import { EventEmitter } from 'node:events';
import { afterEach, describe, expect, it, vi } from 'vitest';

const { createPlainTransport, createWorker } = vi.hoisted(() => ({ createPlainTransport: vi.fn(), createWorker: vi.fn() }));
vi.mock('mediasoup', () => ({ createWorker }));

import { MediasoupSfuService } from '../../src/infrastructure/webrtc/mediasoup-sfu-service.js';

function fakeTransport(id: string) {
  const producer = { id: 'producer-1', kind: 'video', closed: false, appData: { source: 'camera' }, on: vi.fn(), observer: new EventEmitter() };
  const consumer = {
    kind: 'video',
    rtpParameters: { codecs: [{ mimeType: 'video/VP8', payloadType: 101, clockRate: 90000 }], encodings: [{ ssrc: 42 }] },
    setPreferredLayers: vi.fn().mockResolvedValue(undefined),
    on: vi.fn(),
  };
  return {
    id,
    closed: false,
    observer: new EventEmitter(),
    on: vi.fn(),
    close: vi.fn(),
    produce: vi.fn().mockResolvedValue(producer),
    consume: vi.fn().mockResolvedValue(consumer),
    iceParameters: {},
    iceCandidates: [],
    dtlsParameters: {},
  };
}

describe('tap de grabación hacia el recorder', () => {
  afterEach(() => vi.clearAllMocks());

  it('no estima el ancho de banda: ffmpeg no informa y mediasoup terminaba pausando la cámara', async () => {
    createPlainTransport.mockResolvedValue(fakeTransport('tap-1'));
    createWorker.mockResolvedValue({
      on: vi.fn(),
      close: vi.fn(),
      createWebRtcServer: vi.fn().mockResolvedValue({ close: vi.fn() }),
      createRouter: vi.fn().mockResolvedValue({
        close: vi.fn(),
        rtpCapabilities: { codecs: [] },
        createPlainTransport,
        createWebRtcTransport: vi.fn().mockResolvedValue(fakeTransport('send-1')),
      }),
    });
    const sfu = new MediasoupSfuService();
    await sfu.start();
    const room = { meetingId: 'room-1', userId: 'user-1' };
    await sfu.createTransport({ ...room, tenantId: 'tenant-1', direction: 'send' });
    await sfu.produce({ ...room, transportId: 'send-1', kind: 'video', rtpParameters: { codecs: [] }, source: 'camera' });

    const tap = await sfu.prepareRecordingTap({ meetingId: 'room-1', producerId: 'producer-1', listenIp: '127.0.0.1' });

    expect(tap?.tapId).toBe('tap-1');
    expect(createPlainTransport).toHaveBeenCalledWith(expect.objectContaining({ enableBwe: false }));
    await sfu.stop();
  });
});
