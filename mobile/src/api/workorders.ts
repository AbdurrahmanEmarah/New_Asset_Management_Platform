/**
 * The Work Orders service, from docs/contracts/workorders.openapi.json (docs/workorders.md).
 * Gateway: <EXPO_PUBLIC_API_URL>/api/workorders/...
 */
import { createHttp, NotFoundError, type Fetch, type TokenSource } from './http';

export type WorkOrderStatus = 'requested' | 'approved' | 'assigned' | 'in_progress' | 'on_hold' | 'completed' | 'closed' | 'cancelled';
export type Priority = 'low' | 'normal' | 'high' | 'urgent';

export type AssetRef = { id: string; tag: string; name: string };
export type Person = { userId: string; name: string };

export type WorkOrderSummary = {
  id: string;
  number: string;
  title: string;
  status: WorkOrderStatus;
  priority: Priority;
  asset: AssetRef;
  /** The asset's site; parts are planned from stores at this site. */
  siteId: string | null;
  /** yyyy-mm-dd */
  dueOn: string | null;
  overdue: boolean;
  assignee: Person | null;
  requesterName: string;
  updatedAt: string;
};

export type ChecklistItem = {
  id: string;
  text: string;
  /** When set, the step needs a reading in this unit before it can be ticked. */
  unit: string | null;
  done: boolean;
  reading: number | null;
  doneByName: string | null;
  doneAt: string | null;
  needsReading: boolean;
};

export type WorkNote = { id: string; text: string; authorName: string; at: string };
export type LabourEntry = { id: string; minutes: number; note: string | null; byName: string; at: string };
export type ActionOption = { action: string; cannotReason: string | null };

export type WorkOrder = WorkOrderSummary & {
  description: string;
  checklist: ChecklistItem[];
  notes: WorkNote[];
  labour: LabourEntry[];
  labourMinutes: number;
  holdReason: string | null;
  completedAt: string | null;
  completedByName: string | null;
  /** Every move with the reason it can't be made now (null when it can). */
  actions: ActionOption[];
};

/** A change to a work order made on the phone. Saved in the offline queue first, then sent in order. */
export type WorkOrderChange =
  | { kind: 'wo.start'; workOrderId: string; number: string }
  | { kind: 'wo.hold'; workOrderId: string; number: string; reason: string }
  | { kind: 'wo.resume'; workOrderId: string; number: string }
  | { kind: 'wo.complete'; workOrderId: string; number: string; note: string | null }
  | { kind: 'wo.tick'; workOrderId: string; number: string; itemId: string; done: boolean; reading: number | null }
  | { kind: 'wo.note'; workOrderId: string; number: string; text: string }
  | { kind: 'wo.labour'; workOrderId: string; number: string; minutes: number; note: string | null };

export type MyJobsFilter = 'open' | 'overdue';

export type RaiseRequest = { assetId: string; title: string; description: string; priority: Priority };

export interface WorkOrdersApi {
  /** Work orders assigned to me. "open" leaves out completed, closed and cancelled ones. */
  listMine(filter: MyJobsFilter): Promise<WorkOrderSummary[]>;
  /** Null when it doesn't exist or isn't visible to me (404). */
  get(id: string): Promise<WorkOrder | null>;
  /** Report a fault: raises a request on the asset. */
  raise(request: RaiseRequest): Promise<WorkOrder>;
  /** Sends one queued change. A refusal throws RefusedError / AccessDeniedError / NotFoundError with the server's sentence. */
  send(change: WorkOrderChange): Promise<WorkOrder>;
}

const closedStatuses: WorkOrderStatus[] = ['completed', 'closed', 'cancelled'];

export function isOpen(status: WorkOrderStatus): boolean {
  return !closedStatuses.includes(status);
}

export function createWorkOrdersApi(apiUrl: string, getToken: TokenSource, fetchImpl?: Fetch): WorkOrdersApi {
  const request = createHttp(apiUrl, '/api/workorders', getToken, fetchImpl);
  const post = <T,>(path: string, body?: unknown) =>
    request<T>(path, { method: 'POST', ...(body === undefined ? {} : { body: JSON.stringify(body) }) });
  const wo = (id: string) => `/workorders/${encodeURIComponent(id)}`;

  return {
    async listMine(filter) {
      const query = filter === 'overdue' ? '&overdue=true' : '';
      const page = await request<{ items: WorkOrderSummary[] }>(`/workorders?mine=true${query}&pageSize=200`);
      return filter === 'open' ? page.items.filter((w) => isOpen(w.status)) : page.items;
    },
    async get(id) {
      try {
        return await request<WorkOrder>(wo(id));
      } catch (error) {
        if (error instanceof NotFoundError) return null;
        throw error;
      }
    },
    raise: (r) => post<WorkOrder>('/workorders', { assetId: r.assetId, title: r.title, description: r.description, priority: r.priority, checklist: [] }),
    send(change) {
      const base = wo(change.workOrderId);
      switch (change.kind) {
        case 'wo.start':
          return post(`${base}/start`);
        case 'wo.hold':
          return post(`${base}/hold`, { reason: change.reason });
        case 'wo.resume':
          return post(`${base}/resume`);
        case 'wo.complete':
          return post(`${base}/complete`, { note: change.note });
        case 'wo.tick':
          return request(`${base}/checklist/${encodeURIComponent(change.itemId)}`, {
            method: 'PUT',
            body: JSON.stringify({ done: change.done, reading: change.reading }),
          });
        case 'wo.note':
          return post(`${base}/notes`, { text: change.text });
        case 'wo.labour':
          return post(`${base}/labour`, { minutes: change.minutes, note: change.note });
      }
    },
  };
}
