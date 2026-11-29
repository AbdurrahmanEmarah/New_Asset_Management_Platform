/**
 * Work Orders (work orders, PM schedules, meter readings) as the client web app uses them.
 * Source of truth: docs/contracts/workorders.openapi.json (Backend). Gateway prefix /api/workorders.
 */
import { createHttp, type TokenSource } from '../../../../shared/api/http';
import type { StatusKind } from '../../../../shared/ui';

export type WorkOrderStatus = 'requested' | 'approved' | 'assigned' | 'in_progress' | 'on_hold' | 'completed' | 'closed' | 'cancelled';
export type Priority = 'low' | 'normal' | 'high' | 'urgent';
export type WorkAction = 'approve' | 'assign' | 'start' | 'hold' | 'resume' | 'complete' | 'close' | 'cancel' | 'reopen';
export type IntervalUnit = 'days' | 'weeks' | 'months' | 'meter';

export interface Person { userId: string; name: string }
export interface AssetRef { id: string; tag: string; name: string }
/** Every action the work order knows, with why it can't be done now (null when it can). */
export interface ActionOption { action: WorkAction; cannotReason: string | null }

export interface ChecklistItem {
  id: string;
  text: string;
  /** When set, ticking needs a reading in this unit. */
  unit: string | null;
  done: boolean;
  reading: number | null;
  doneByName: string | null;
  doneAt: string | null;
  needsReading: boolean;
}
export interface WorkNote { id: string; text: string; authorName: string; at: string }
export interface LabourEntry { id: string; minutes: number; note: string | null; byName: string; at: string }

export interface WorkOrderSummary {
  id: string;
  number: string;
  title: string;
  status: WorkOrderStatus;
  priority: Priority;
  asset: AssetRef;
  siteId: string | null;
  dueOn: string | null;
  overdue: boolean;
  assignee: Person | null;
  requesterName: string;
  scheduleId: string | null;
  updatedAt: string;
}

export interface WorkOrder extends WorkOrderSummary {
  description: string;
  requester: Person | null;
  checklist: ChecklistItem[];
  notes: WorkNote[];
  labour: LabourEntry[];
  labourMinutes: number;
  holdReason: string | null;
  cancelReason: string | null;
  createdAt: string;
  completedAt: string | null;
  completedByName: string | null;
  closedAt: string | null;
  cannotEditReason: string | null;
  actions: ActionOption[];
}

export interface WorkOrderPage { items: WorkOrderSummary[]; total: number; page: number; pageSize: number }

export interface WorkOrderQuery {
  status: WorkOrderStatus | null;
  siteId: string | null;
  assigneeId: string | null;
  assetId: string | null;
  overdue: boolean;
  mine: boolean;
  search: string;
  /** Due on or after this day (YYYY-MM-DD). */
  dueAfter?: string | null;
  /** Due before this day, exclusive (YYYY-MM-DD). */
  dueBefore?: string | null;
  page: number;
  pageSize: number;
}

export const ALL_WORK: WorkOrderQuery = { status: null, siteId: null, assigneeId: null, assetId: null, overdue: false, mine: false, search: '', page: 1, pageSize: 25 };

export interface ChecklistInput { text: string; unit: string | null }
export interface RaiseWorkOrder { assetId: string; title: string; description: string; priority: Priority; dueOn: string | null; checklist: ChecklistInput[] }
export interface WorkOrderEdit { title: string; description: string; priority: Priority; dueOn: string | null }

export interface Schedule {
  id: string;
  title: string;
  description: string;
  assetId: string | null;
  assetTypeId: string | null;
  siteId: string | null;
  every: number;
  unit: IntervalUnit;
  meterUnit: string | null;
  leadDays: number;
  priority: Priority;
  autoApprove: boolean;
  checklist: ChecklistInput[];
  nextDueOn: string | null;
  active: boolean;
  openWorkOrders: number;
}

/** Either assetId, or assetTypeId + siteId (every asset of that type at the site). */
export interface ScheduleInput {
  title: string;
  description: string;
  assetId: string | null;
  assetTypeId: string | null;
  siteId: string | null;
  every: number;
  unit: IntervalUnit;
  meterUnit: string | null;
  leadDays: number;
  priority: Priority;
  autoApprove: boolean;
  checklist: ChecklistInput[];
  firstDueOn: string | null;
  active: boolean;
}

export interface WorkOrdersApi {
  list(query: WorkOrderQuery): Promise<WorkOrderPage>;
  get(id: string): Promise<WorkOrder>;
  raise(body: RaiseWorkOrder): Promise<WorkOrder>;
  edit(id: string, body: WorkOrderEdit): Promise<WorkOrder>;
  assignees(assetId: string): Promise<Person[]>;
  /** approve, start, resume, close: no body. */
  act(id: string, action: 'approve' | 'start' | 'resume' | 'close'): Promise<WorkOrder>;
  assign(id: string, assigneeId: string | null): Promise<WorkOrder>;
  /** hold, cancel, reopen need a reason. */
  withReason(id: string, action: 'hold' | 'cancel' | 'reopen', reason: string): Promise<WorkOrder>;
  complete(id: string, note: string | null): Promise<WorkOrder>;
  addChecklistItem(id: string, item: ChecklistInput): Promise<WorkOrder>;
  tick(id: string, itemId: string, done: boolean, reading: number | null): Promise<WorkOrder>;
  addNote(id: string, text: string): Promise<WorkOrder>;
  addLabour(id: string, minutes: number, note: string | null): Promise<WorkOrder>;
  schedules(assetId?: string): Promise<Schedule[]>;
  createSchedule(body: ScheduleInput): Promise<Schedule>;
  updateSchedule(id: string, body: ScheduleInput): Promise<Schedule>;
  deleteSchedule(id: string): Promise<void>;
}

export function createWorkOrdersApi(gatewayUrl: string, getToken: TokenSource): WorkOrdersApi {
  const request = createHttp(`${gatewayUrl.replace(/\/$/, '')}/api/workorders`, getToken);
  const send = <T,>(method: string, path: string, body?: unknown) =>
    request<T>(path, { method, body: body === undefined ? undefined : JSON.stringify(body) });

  return {
    list: (q) => {
      const p = new URLSearchParams();
      if (q.status) p.set('status', q.status);
      if (q.siteId) p.set('siteId', q.siteId);
      if (q.assigneeId) p.set('assigneeId', q.assigneeId);
      if (q.assetId) p.set('assetId', q.assetId);
      if (q.overdue) p.set('overdue', 'true');
      if (q.mine) p.set('mine', 'true');
      if (q.search.trim()) p.set('search', q.search.trim());
      if (q.dueAfter) p.set('dueAfter', q.dueAfter);
      if (q.dueBefore) p.set('dueBefore', q.dueBefore);
      p.set('page', String(q.page));
      p.set('pageSize', String(q.pageSize));
      return request(`/workorders?${p.toString()}`);
    },
    get: (id) => request(`/workorders/${id}`),
    raise: (body) => send('POST', '/workorders', body),
    edit: (id, body) => send('PUT', `/workorders/${id}`, body),
    assignees: (assetId) => request(`/workorders/assignees?assetId=${encodeURIComponent(assetId)}`),
    act: (id, action) => send('POST', `/workorders/${id}/${action}`),
    assign: (id, assigneeId) => send('POST', `/workorders/${id}/assign`, { assigneeId }),
    withReason: (id, action, reason) => send('POST', `/workorders/${id}/${action}`, { reason }),
    complete: (id, note) => send('POST', `/workorders/${id}/complete`, { note }),
    addChecklistItem: (id, item) => send('POST', `/workorders/${id}/checklist`, item),
    tick: (id, itemId, done, reading) => send('PUT', `/workorders/${id}/checklist/${itemId}`, { done, reading }),
    addNote: (id, text) => send('POST', `/workorders/${id}/notes`, { text }),
    addLabour: (id, minutes, note) => send('POST', `/workorders/${id}/labour`, { minutes, note }),
    schedules: (assetId) => request(`/pm-schedules${assetId ? `?assetId=${encodeURIComponent(assetId)}` : ''}`),
    createSchedule: (body) => send('POST', '/pm-schedules', body),
    updateSchedule: (id, body) => send('PUT', `/pm-schedules/${id}`, body),
    deleteSchedule: (id) => send('DELETE', `/pm-schedules/${id}`),
  };
}

export const WORK_STATUS: Record<WorkOrderStatus, { label: string; kind: StatusKind }> = {
  requested: { label: 'Requested', kind: 'none' },
  approved: { label: 'Approved', kind: 'info' },
  assigned: { label: 'Assigned', kind: 'info' },
  in_progress: { label: 'In progress', kind: 'ok' },
  on_hold: { label: 'On hold', kind: 'warn' },
  completed: { label: 'Completed', kind: 'ok' },
  closed: { label: 'Closed', kind: 'none' },
  cancelled: { label: 'Cancelled', kind: 'none' },
};

/** Board columns, in life-cycle order (closed and cancelled stay in the list view). */
export const BOARD_COLUMNS: WorkOrderStatus[] = ['requested', 'approved', 'assigned', 'in_progress', 'on_hold', 'completed'];

export const PRIORITY: Record<Priority, { label: string; kind: StatusKind }> = {
  urgent: { label: 'Urgent', kind: 'fault' },
  high: { label: 'High', kind: 'warn' },
  normal: { label: 'Normal', kind: 'none' },
  low: { label: 'Low', kind: 'none' },
};

export const ACTION_LABELS: Record<WorkAction, string> = {
  approve: 'Approve',
  assign: 'Assign',
  start: 'Start',
  hold: 'Put on hold',
  resume: 'Resume',
  complete: 'Mark complete',
  close: 'Close',
  cancel: 'Cancel work order',
  reopen: 'Reopen',
};

export const INTERVAL_LABELS: Record<IntervalUnit, string> = { days: 'days', weeks: 'weeks', months: 'months', meter: 'on the meter' };

/** "Every 3 months", "Every 10,000 km". */
export function intervalText(s: Pick<Schedule, 'every' | 'unit' | 'meterUnit'>): string {
  if (s.unit === 'meter') return `Every ${s.every.toLocaleString('en-US')} ${s.meterUnit ?? ''}`.trim();
  const unit = s.every === 1 ? s.unit.replace(/s$/, '') : s.unit;
  return `Every ${s.every === 1 ? '' : `${s.every} `}${unit}`;
}
