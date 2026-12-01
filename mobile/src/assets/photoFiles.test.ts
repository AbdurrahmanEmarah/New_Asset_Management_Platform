import { MockAssetsApi } from '@/api/mockAssets';
import { RefusedError } from '@/api/http';
import { createSender } from '@/offline/send';
import { cleanOrphanPhotos, deleteUploadedPhoto, ORPHAN_AGE_MS, type PhotoFiles, type StoredPhoto } from './photoFiles';

const kept = (name: string) => `file:///data/app/files/pending-photos/${name}`;

function memoryFiles(photos: StoredPhoto[]): PhotoFiles & { left: () => string[] } {
  let files = [...photos];
  return {
    list: () => files,
    remove: (uri) => {
      files = files.filter((f) => f.uri !== uri);
    },
    left: () => files.map((f) => f.uri),
  };
}

const now = Date.UTC(2026, 11, 1);
const day = 24 * 60 * 60 * 1000;

describe('photo clean-up', () => {
  it('deletes the phone’s copy after a confirmed upload', async () => {
    const files = memoryFiles([{ uri: kept('a.jpg'), modified: now }]);
    const send = createSender({ workorders: null, assets: new MockAssetsApi({ latency: 0 }), photoFiles: files });
    const result = await send({ kind: 'asset.photo', assetId: 'a-417', assetTag: 'INV-00417', uri: kept('a.jpg'), fileName: 'a.jpg', contentType: 'image/jpeg' });
    expect(result).toEqual({ status: 'sent' });
    expect(files.left()).toEqual([]);
  });

  it('keeps the copy when the upload was refused (it waits for review) or failed', async () => {
    const files = memoryFiles([{ uri: kept('a.jpg'), modified: now }]);
    const assets = new MockAssetsApi({ latency: 0 });
    jest.spyOn(assets, 'uploadDocument').mockRejectedValueOnce(new RefusedError('This asset is retired.', 409));
    const send = createSender({ workorders: null, assets, photoFiles: files });
    const photo = { kind: 'asset.photo' as const, assetId: 'a-417', assetTag: 'INV-00417', uri: kept('a.jpg'), fileName: 'a.jpg', contentType: 'image/jpeg' };
    expect(await send(photo)).toEqual({ status: 'conflict', message: 'This asset is retired.' });
    assets.online = false;
    await expect(send(photo)).rejects.toThrow();
    expect(files.left()).toEqual([kept('a.jpg')]);
  });

  it('never deletes a photo the app didn’t copy (camera cache, browser blob)', () => {
    const files = memoryFiles([]);
    const remove = jest.spyOn(files, 'remove');
    expect(deleteUploadedPhoto('blob:http://localhost/123', files)).toBe(false);
    expect(remove).not.toHaveBeenCalled();
  });

  it('at start, removes orphans older than 7 days but keeps waiting and recent photos', () => {
    const files = memoryFiles([
      { uri: kept('old-orphan.jpg'), modified: now - 8 * day },
      { uri: kept('old-but-waiting.jpg'), modified: now - 30 * day },
      { uri: kept('recent-orphan.jpg'), modified: now - 2 * day },
      { uri: kept('no-date.jpg'), modified: null },
    ]);
    const removed = cleanOrphanPhotos(new Set([kept('old-but-waiting.jpg')]), now, files);
    expect(removed).toBe(1);
    expect(files.left()).toEqual([kept('old-but-waiting.jpg'), kept('recent-orphan.jpg'), kept('no-date.jpg')]);
    expect(ORPHAN_AGE_MS).toBe(7 * day);
  });

  it('never throws when the folder can’t be read', () => {
    expect(cleanOrphanPhotos(new Set(), now, { list: () => { throw new Error('no folder'); }, remove: jest.fn() })).toBe(0);
  });
});
