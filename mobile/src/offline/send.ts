import type { AssetsApi } from '@/api/assets';
import { AccessDeniedError, isTryAgainSoon, NotFoundError, RefusedError } from '@/api/http';
import { ApiError, type Change, type SendResult } from '@/api/types';
import type { InventoryApi, PartChange } from '@/api/inventory';
import type { WorkOrderChange, WorkOrdersApi } from '@/api/workorders';
import { deleteUploadedPhoto, type PhotoFiles } from '@/assets/photoFiles';
import type { Sender } from './queue';

/**
 * Sends one queued change to the right service.
 * A refusal the person must see (400/403/404/409/413) becomes a conflict with the server's sentence, for the
 * technician to review; anything else is thrown, so the change stays first in line and is retried.
 */
export function createSender(apis: {
  workorders: WorkOrdersApi | null;
  assets: AssetsApi | null;
  inventory?: InventoryApi | null;
  /** Where kept photos live; the phone's copy is deleted once the upload is confirmed. */
  photoFiles?: PhotoFiles;
}): Sender {
  return async (change: Change): Promise<SendResult> => {
    try {
      if (change.kind === 'asset.photo') {
        if (!apis.assets) throw new ApiError('Sign in to send this photo.');
        await apis.assets.uploadDocument(change.assetId, {
          uri: change.uri,
          name: change.fileName,
          type: change.contentType,
          sizeBytes: change.sizeBytes,
        });
        deleteUploadedPhoto(change.uri, apis.photoFiles);
      } else if (change.kind.startsWith('part.')) {
        if (!apis.inventory) throw new ApiError('Sign in to send this change.');
        await apis.inventory.send(change as PartChange);
      } else {
        if (!apis.workorders) throw new ApiError('Sign in to send this change.');
        await apis.workorders.send(change as WorkOrderChange);
      }
      return { status: 'sent' };
    } catch (error) {
      if (isTryAgainSoon(error)) throw error;
      if (error instanceof RefusedError || error instanceof AccessDeniedError || error instanceof NotFoundError) {
        return { status: 'conflict', message: error.message };
      }
      throw error;
    }
  };
}
