import type { PartChange } from './inventory';
import type { WorkOrderChange } from './workorders';

export type StatusKind = 'ok' | 'warn' | 'fault' | 'info' | 'none';

/** A photo taken on the phone, to be attached to an asset (POST /api/documents/assets/{id}/documents). */
export type AssetPhotoChange = {
  kind: 'asset.photo';
  assetId: string;
  assetTag: string;
  uri: string;
  fileName: string;
  contentType: string;
  sizeBytes?: number;
  /** Set when the photo was taken from a job, so the job can show it. */
  workOrderId?: string;
};

/** Anything the offline queue can hold. */
export type Change = WorkOrderChange | PartChange | AssetPhotoChange;

/** The work order a change belongs to (its own moves and its parts); later changes to the same job wait behind a refused one. */
export function workOrderOf(change: Change): string | null {
  return change.kind === 'asset.photo' ? null : change.workOrderId;
}

/** What the server said about one change. */
export type SendResult =
  | { status: 'sent' }
  /** The server refused it for a reason the technician must see (409/400 with a plain-language detail). */
  | { status: 'conflict'; message: string };

/** Thrown when the server can't be reached; the change stays queued and is retried. */
export class OfflineError extends Error {
  constructor(message = 'No connection.') {
    super(message);
    this.name = 'OfflineError';
  }
}

/** Thrown for any other failure, with a message that can be shown as-is. */
export class ApiError extends Error {
  constructor(message: string) {
    super(message);
    this.name = 'ApiError';
  }
}
