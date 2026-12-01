import { Directory, File, Paths } from 'expo-file-system';
import { Platform } from 'react-native';

/** Photos waiting to upload are copied here (see photos.ts), out of the camera cache. */
export const PHOTO_DIR = 'pending-photos';

/** Orphans older than this are removed at start: a photo whose change was discarded or lost. */
export const ORPHAN_AGE_MS = 7 * 24 * 60 * 60 * 1000;

export type StoredPhoto = { uri: string; modified: number | null };

/** The files in the photo folder. Injected in tests. */
export interface PhotoFiles {
  list(): StoredPhoto[];
  remove(uri: string): void;
}

/** True for a copy this app made, as opposed to the browser's or the camera's own URI. */
export function isKeptPhoto(uri: string): boolean {
  return uri.includes(`/${PHOTO_DIR}/`);
}

export const devicePhotoFiles: PhotoFiles = {
  list() {
    if (Platform.OS === 'web') return [];
    const dir = new Directory(Paths.document, PHOTO_DIR);
    if (!dir.exists) return [];
    return dir
      .list()
      .filter((entry): entry is File => entry instanceof File)
      .map((f) => ({ uri: f.uri, modified: f.modificationTime ?? null }));
  },
  remove(uri) {
    const file = new File(uri);
    if (file.exists) file.delete();
  },
};

/** After the server confirmed an upload: the phone's copy is no longer needed. Never throws. */
export function deleteUploadedPhoto(uri: string, files: PhotoFiles = devicePhotoFiles): boolean {
  if (!isKeptPhoto(uri)) return false;
  try {
    files.remove(uri);
    return true;
  } catch {
    return false;
  }
}

/**
 * At start: removes kept photos that no queued change refers to and that are older than 7 days.
 * A photo still waiting (or waiting for review) is never removed, however old.
 */
export function cleanOrphanPhotos(referenced: ReadonlySet<string>, now: number, files: PhotoFiles = devicePhotoFiles): number {
  let removed = 0;
  let list: StoredPhoto[];
  try {
    list = files.list();
  } catch {
    return 0;
  }
  for (const photo of list) {
    if (referenced.has(photo.uri)) continue;
    if (photo.modified === null || now - photo.modified < ORPHAN_AGE_MS) continue;
    try {
      files.remove(photo.uri);
      removed++;
    } catch {
      // Try again next start.
    }
  }
  return removed;
}
