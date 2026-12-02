import type { Change, StatusKind } from '@/api/types';
import type { PartChange } from '@/api/inventory';
import { describePartChange } from './parts';
import type { ActionOption, Priority, WorkOrder, WorkOrderChange, WorkOrderStatus } from '@/api/workorders';

/** The moves a technician makes in the field. Office moves (approve, assign, close…) stay in the web app. */
export const FIELD_ACTIONS = ['start', 'hold', 'resume', 'complete'] as const;
export type FieldAction = (typeof FIELD_ACTIONS)[number];

export const statusLabel: Record<WorkOrderStatus, { label: string; kind: StatusKind }> = {
  requested: { label: 'Requested', kind: 'info' },
  approved: { label: 'Approved', kind: 'info' },
  assigned: { label: 'Assigned', kind: 'info' },
  in_progress: { label: 'In progress', kind: 'ok' },
  on_hold: { label: 'On hold', kind: 'warn' },
  completed: { label: 'Completed', kind: 'none' },
  closed: { label: 'Closed', kind: 'none' },
  cancelled: { label: 'Cancelled', kind: 'none' },
};

export const priorityLabel: Record<Priority, { label: string; kind: StatusKind }> = {
  urgent: { label: 'Urgent', kind: 'fault' },
  high: { label: 'High', kind: 'warn' },
  normal: { label: 'Normal', kind: 'info' },
  low: { label: 'Low', kind: 'none' },
};

export function checklistReason(wo: Pick<WorkOrder, 'checklist'>): string | null {
  const open = wo.checklist.filter((s) => !s.done).length;
  if (open === 0) return null;
  const n = wo.checklist.length;
  return `Finish the checklist first: ${open} of ${n} ${n === 1 ? 'step is' : 'steps are'} not done.`;
}

/**
 * The field moves as this phone sees them. Used for the sample API, and in place of the server's
 * `actions` while changes to this job are still waiting on the phone (the server's list is then out of date).
 */
export function localActions(wo: Pick<WorkOrder, 'status' | 'checklist'>): ActionOption[] {
  const s = wo.status;
  const reason = (ok: boolean, sentence: string) => (ok ? null : sentence);
  return [
    { action: 'start', cannotReason: reason(s === 'approved' || s === 'assigned', startReason(s)) },
    { action: 'hold', cannotReason: reason(s === 'in_progress', 'Only a job in progress can be put on hold.') },
    { action: 'resume', cannotReason: reason(s === 'on_hold', 'Only a job on hold can be resumed.') },
    {
      action: 'complete',
      cannotReason: s === 'in_progress' ? checklistReason(wo) : s === 'on_hold' ? 'Resume the job before completing it.' : 'Start the job before completing it.',
    },
  ];
}

function startReason(s: WorkOrderStatus): string {
  switch (s) {
    case 'requested':
      return 'This request is waiting for a planner to approve it.';
    case 'in_progress':
      return 'This job is already started.';
    case 'on_hold':
      return 'This job is on hold. Resume it instead.';
    default:
      return 'This job is finished.';
  }
}

/** Null when the reading can be used, else what to fix. Accepts "8.4" and "8,4". */
export function parseReading(value: string): number | null {
  const t = value.trim().replace(',', '.');
  return /^-?\d+(\.\d+)?$/.test(t) ? Number(t) : null;
}

/** The job as the technician sees it: the server's copy with changes still waiting on the phone applied. */
export function applyChanges(wo: WorkOrder, changes: readonly Change[], me = 'You'): WorkOrder {
  let next = wo;
  const now = new Date().toISOString();
  for (const c of changes) {
    if (c.kind === 'asset.photo' || c.workOrderId !== wo.id) continue;
    switch (c.kind) {
      case 'wo.start':
      case 'wo.resume':
        next = { ...next, status: 'in_progress', holdReason: null };
        break;
      case 'wo.hold':
        next = { ...next, status: 'on_hold', holdReason: c.reason };
        break;
      case 'wo.complete':
        next = { ...next, status: 'completed', completedByName: me, completedAt: now };
        break;
      case 'wo.tick':
        next = {
          ...next,
          checklist: next.checklist.map((s) =>
            s.id === c.itemId ? { ...s, done: c.done, reading: c.done ? c.reading : null, doneByName: c.done ? me : null, doneAt: c.done ? now : null } : s,
          ),
        };
        break;
      case 'wo.note':
        next = { ...next, notes: [...next.notes, { id: `local-${next.notes.length}`, text: c.text, authorName: me, at: now }] };
        break;
      case 'wo.labour':
        next = {
          ...next,
          labour: [...next.labour, { id: `local-${next.labour.length}`, minutes: c.minutes, note: c.note, byName: me, at: now }],
          labourMinutes: next.labourMinutes + c.minutes,
        };
        break;
    }
  }
  return next;
}

const months = ['Jan', 'Feb', 'Mar', 'Apr', 'May', 'Jun', 'Jul', 'Aug', 'Sep', 'Oct', 'Nov', 'Dec'];

/** "Overdue", "Today", "26 Nov", or "No due date". */
export function dueLabel(dueOn: string | null, overdue: boolean, today: Date = new Date()): string {
  if (!dueOn) return 'No due date';
  if (overdue) return 'Overdue';
  const [y, m, d] = dueOn.split('-').map(Number) as [number, number, number];
  if (y === today.getFullYear() && m === today.getMonth() + 1 && d === today.getDate()) return 'Today';
  return `${d} ${months[m - 1]}`;
}

export function formatMinutes(total: number): string {
  const h = Math.floor(total / 60);
  const m = total % 60;
  return h === 0 ? `${m} min` : m === 0 ? `${h} h` : `${h} h ${m} min`;
}

export function describeWorkOrderChange(c: WorkOrderChange): string {
  switch (c.kind) {
    case 'wo.start':
      return `${c.number}: start`;
    case 'wo.hold':
      return `${c.number}: put on hold`;
    case 'wo.resume':
      return `${c.number}: resume`;
    case 'wo.complete':
      return `${c.number}: complete`;
    case 'wo.tick':
      return `${c.number}: checklist step ${c.done ? 'ticked' : 'unticked'}${c.reading !== null ? ` (${c.reading})` : ''}`;
    case 'wo.note':
      return `${c.number}: note`;
    case 'wo.labour':
      return `${c.number}: ${formatMinutes(c.minutes)} of labour`;
  }
}

/** One line about a queued change, for the Me screen and the offline banner. */
export function describeChange(c: Change): string {
  if (c.kind === 'asset.photo') return `${c.assetTag}: photo ${c.fileName}`;
  if (c.kind.startsWith('part.')) return describePartChange(c as PartChange);
  return describeWorkOrderChange(c as WorkOrderChange);
}
