/**
 * In-memory Work Orders with the service's rules (status moves, reasons, checklist readings, PM
 * schedules), shaped like docs/contracts/workorders.openapi.json. Used by the tests and the demo.
 * Asset and site ids match demoAssets.ts and demo.ts.
 */
import { ApiError } from '../../../../shared/api/http';
import type {
  ActionOption, ChecklistItem, Person, Schedule, ScheduleInput, WorkAction, WorkOrder, WorkOrderStatus, WorkOrdersApi,
} from './workorders';

const invalid = (errors: Record<string, string[]>) => new ApiError(400, 'Fix the highlighted fields and try again.', errors);
const clone = <T,>(v: T): T => structuredClone(v);

const ASSETS: Record<string, { tag: string; name: string; siteId: string }> = {
  a1: { tag: 'HVAC-000417', name: 'Chiller CH-2', siteId: 'tower-b' },
  a2: { tag: 'HVAC-000418', name: 'Chiller CH-3', siteId: 'tower-b' },
  a3: { tag: 'HVAC-000502', name: 'AHU-04 Lobby', siteId: 'hq' },
  a5: { tag: 'VEH-000112', name: 'Fleet van V-112', siteId: 'north' },
};

const PEOPLE: Person[] = [{ userId: 'u-yusuf', name: 'Yusuf Rahman' }, { userId: 'u-sara', name: 'Sara Nasser' }];
const ME: Person = { userId: 'u-mona', name: 'Mona Haddad' };
const OPEN: WorkOrderStatus[] = ['requested', 'approved', 'assigned', 'in_progress', 'on_hold'];
const ACTIONS: WorkAction[] = ['approve', 'assign', 'start', 'hold', 'resume', 'complete', 'close', 'cancel', 'reopen'];

const item = (id: string, text: string, unit: string | null = null, done = false, reading: number | null = null): ChecklistItem =>
  ({ id, text, unit, done, reading, doneByName: done ? 'Yusuf Rahman' : null, doneAt: done ? '2026-11-28T09:00:00Z' : null, needsReading: unit !== null });

type Stored = Omit<WorkOrder, 'actions' | 'cannotEditReason' | 'overdue' | 'labourMinutes'>;

function wo(n: number, assetId: string, title: string, status: WorkOrderStatus, priority: WorkOrder['priority'], dueOn: string | null, extra: Partial<Stored> = {}): Stored {
  const a = ASSETS[assetId]!;
  return {
    id: `wo${n}`, number: `WO-${String(n).padStart(6, '0')}`, title, description: '', status, priority,
    asset: { id: assetId, tag: a.tag, name: a.name }, siteId: a.siteId, dueOn, requester: ME, requesterName: ME.name,
    assignee: ['assigned', 'in_progress', 'on_hold', 'completed', 'closed'].includes(status) ? PEOPLE[0]! : null,
    scheduleId: null, checklist: [], notes: [], labour: [], holdReason: null, cancelReason: null,
    createdAt: '2026-11-20T09:00:00Z', updatedAt: '2026-11-27T09:00:00Z', completedAt: null, completedByName: null, closedAt: null,
    ...extra,
  };
}

const SEEDS: Stored[] = [
  wo(1, 'a3', 'Water leak above the server room ceiling', 'requested', 'urgent', '2026-11-29'),
  wo(2, 'a1', 'Condenser fan 2 vibration high', 'assigned', 'high', '2026-12-01', { description: 'Vibration alarm on fan 2 since Tuesday.' }),
  wo(3, 'a1', 'Quarterly chiller service', 'in_progress', 'normal', '2026-11-25', {
    scheduleId: 's1',
    checklist: [item('c1', 'Check refrigerant pressure', 'bar', true, 7.2), item('c2', 'Clean condenser coils'), item('c3', 'Record compressor current', 'A')],
    notes: [{ id: 'n1', text: 'Coils are very dirty; may take longer.', authorName: 'Yusuf Rahman', at: '2026-11-28T10:00:00Z' }],
    labour: [{ id: 'l1', minutes: 45, note: 'Pressure checks', byName: 'Yusuf Rahman', at: '2026-11-28T10:30:00Z' }],
  }),
  wo(4, 'a5', '10,000 km service', 'on_hold', 'normal', '2026-12-03', { holdReason: 'Waiting for parts' }),
  wo(5, 'a2', 'Replace thermostat', 'completed', 'low', '2026-11-20', { completedAt: '2026-11-21T09:00:00Z', completedByName: 'Yusuf Rahman' }),
  wo(6, 'a2', 'Annual inspection', 'approved', 'normal', '2026-12-10'),
];

const SCHEDULE_SEEDS: Schedule[] = [
  { id: 's1', title: 'Quarterly chiller service', description: 'Full service per the maintenance manual.', assetId: 'a1', assetTypeId: null, siteId: null,
    every: 3, unit: 'months', meterUnit: null, leadDays: 7, priority: 'normal', autoApprove: true,
    checklist: [{ text: 'Check refrigerant pressure', unit: 'bar' }, { text: 'Clean condenser coils', unit: null }], nextDueOn: '2027-02-25', active: true, openWorkOrders: 1 },
  { id: 's2', title: 'Fleet service', description: '', assetId: null, assetTypeId: 't-veh', siteId: 'north',
    every: 10000, unit: 'meter', meterUnit: 'km', leadDays: 0, priority: 'normal', autoApprove: false, checklist: [], nextDueOn: null, active: false, openWorkOrders: 0 },
];

export interface DemoWorkOptions {
  now?: () => Date;
  /** Simulates the caller's permissions: the reason an action is refused, or null. */
  whoReason?: (action: WorkAction, w: WorkOrder) => string | null;
}

export function createDemoWorkOrdersApi(options: DemoWorkOptions = {}): WorkOrdersApi {
  const now = options.now ?? (() => new Date());
  const today = () => now().toISOString().slice(0, 10);
  let orders: Stored[] = clone(SEEDS);
  let schedules: Schedule[] = clone(SCHEDULE_SEEDS);
  let next = 7;

  function statusReason(action: WorkAction, w: Stored): string | null {
    const s = w.status;
    switch (action) {
      case 'approve': return s === 'requested' ? null : 'Only requested work can be approved.';
      case 'assign': return s === 'approved' || s === 'assigned' ? null : 'Work can be assigned once it is approved and before it starts.';
      case 'start': return s === 'assigned' ? null : s === 'approved' ? 'Assign someone before the work can start.' : 'Only assigned work can be started.';
      case 'hold': return s === 'assigned' || s === 'in_progress' ? null : 'Only assigned or started work can be put on hold.';
      case 'resume': return s === 'on_hold' ? null : 'Only work on hold can be resumed.';
      case 'complete': {
        if (s !== 'in_progress') return 'Only work in progress can be marked complete.';
        const left = w.checklist.filter((c) => !c.done).length;
        return left ? `Tick the ${left} remaining checklist ${left === 1 ? 'step' : 'steps'} first.` : null;
      }
      case 'close': return s === 'completed' ? null : 'Only completed work can be closed.';
      case 'cancel': return OPEN.includes(s) && s !== 'in_progress' ? null : s === 'in_progress' ? 'Put the work on hold before cancelling it.' : 'This work order is already finished.';
      case 'reopen': return s === 'completed' || s === 'closed' || s === 'cancelled' ? null : 'Only finished work can be reopened.';
    }
  }

  const overdue = (w: Stored) => Boolean(w.dueOn && w.dueOn < today() && OPEN.includes(w.status));
  const toWo = (w: Stored): WorkOrder => {
    const view: WorkOrder = {
      ...clone(w), overdue: overdue(w), labourMinutes: w.labour.reduce((n, l) => n + l.minutes, 0), actions: [],
      cannotEditReason: OPEN.includes(w.status) ? null : `${w.number} is ${w.status}, so it can't be edited. Reopen it first.`,
    };
    view.actions = ACTIONS.map((action): ActionOption => ({ action, cannotReason: statusReason(action, w) ?? options.whoReason?.(action, view) ?? null }));
    return view;
  };
  const summary = (w: Stored) => {
    const v = toWo(w);
    return { id: v.id, number: v.number, title: v.title, status: v.status, priority: v.priority, asset: v.asset, siteId: v.siteId, dueOn: v.dueOn,
      overdue: v.overdue, assignee: v.assignee, requesterName: v.requesterName, scheduleId: v.scheduleId, updatedAt: v.updatedAt };
  };
  const find = (id: string) => {
    const w = orders.find((x) => x.id === id);
    if (!w) throw new ApiError(404, 'No work order has this id.');
    return w;
  };
  function move(id: string, action: WorkAction, change: (w: Stored) => void): WorkOrder {
    const w = find(id);
    const reason = toWo(w).actions.find((a) => a.action === action)!.cannotReason;
    if (reason) throw new ApiError(409, reason);
    change(w);
    w.updatedAt = now().toISOString();
    return toWo(w);
  }
  const needReason = (reason: string) => { if (reason.trim().length < 3) throw invalid({ reason: ['Say why, in a few words. It goes on the timeline.'] }); };

  function checkSchedule(body: ScheduleInput) {
    const errors: Record<string, string[]> = {};
    if (!body.title.trim()) errors.title = ['Give the schedule a title, e.g. "Quarterly service".'];
    if (!body.assetId && !(body.assetTypeId && body.siteId)) errors.assetId = ['Choose an asset, or an asset type and a site.'];
    if (!Number.isInteger(body.every) || body.every < 1) errors.every = ['Use a whole number of 1 or more.'];
    if (body.unit === 'meter' && !body.meterUnit?.trim()) errors.meterUnit = ['Say which meter, e.g. km or hours.'];
    if (body.leadDays < 0) errors.leadDays = ['Use 0 or more days.'];
    if (Object.keys(errors).length) throw invalid(errors);
  }
  const toSchedule = (id: string, body: ScheduleInput, openWorkOrders: number): Schedule => ({
    id, title: body.title.trim(), description: body.description.trim(), assetId: body.assetId, assetTypeId: body.assetId ? null : body.assetTypeId,
    siteId: body.assetId ? null : body.siteId, every: body.every, unit: body.unit, meterUnit: body.unit === 'meter' ? body.meterUnit : null,
    leadDays: body.leadDays, priority: body.priority, autoApprove: body.autoApprove, checklist: clone(body.checklist),
    nextDueOn: body.active ? body.firstDueOn : null, active: body.active, openWorkOrders,
  });

  return {
    list: async (q) => {
      const term = q.search.trim().toLowerCase();
      const rows = orders
        .filter((w) => !q.status || w.status === q.status)
        .filter((w) => !q.siteId || w.siteId === q.siteId)
        .filter((w) => !q.assigneeId || w.assignee?.userId === q.assigneeId)
        .filter((w) => !q.assetId || w.asset.id === q.assetId)
        .filter((w) => !q.overdue || overdue(w))
        .filter((w) => !q.mine || w.assignee?.userId === ME.userId)
        .filter((w) => !q.dueAfter || (w.dueOn !== null && w.dueOn >= q.dueAfter))
        .filter((w) => !q.dueBefore || (w.dueOn !== null && w.dueOn < q.dueBefore))
        .filter((w) => !term || w.number.toLowerCase().includes(term) || w.title.toLowerCase().includes(term))
        .sort((x, y) => y.number.localeCompare(x.number));
      const start = (q.page - 1) * q.pageSize;
      return { items: rows.slice(start, start + q.pageSize).map(summary), total: rows.length, page: q.page, pageSize: q.pageSize };
    },
    get: async (id) => toWo(find(id)),
    raise: async (body) => {
      const errors: Record<string, string[]> = {};
      if (!body.title.trim()) errors.title = ['Say what is wrong, e.g. "Water leak above the server room".'];
      if (!ASSETS[body.assetId]) errors.assetId = ['Choose the asset this is about.'];
      if (Object.keys(errors).length) throw invalid(errors);
      const a = ASSETS[body.assetId]!;
      const n = next++;
      const w: Stored = {
        ...wo(n, body.assetId, body.title.trim(), 'requested', body.priority, body.dueOn),
        description: body.description.trim(), siteId: a.siteId, createdAt: now().toISOString(), updatedAt: now().toISOString(),
        checklist: body.checklist.map((c, i) => item(`c-new-${n}-${i}`, c.text, c.unit)),
      };
      orders = [...orders, w];
      return toWo(w);
    },
    edit: async (id, body) => {
      const w = find(id);
      const reason = toWo(w).cannotEditReason;
      if (reason) throw new ApiError(409, reason);
      if (!body.title.trim()) throw invalid({ title: ['A work order needs a title.'] });
      Object.assign(w, { title: body.title.trim(), description: body.description.trim(), priority: body.priority, dueOn: body.dueOn, updatedAt: now().toISOString() });
      return toWo(w);
    },
    assignees: async (assetId) => {
      if (!ASSETS[assetId]) throw new ApiError(404, 'No asset has this id.');
      return clone(PEOPLE);
    },
    act: async (id, action) => move(id, action, (w) => {
      if (action === 'approve') w.status = 'approved';
      if (action === 'start' || action === 'resume') { w.status = 'in_progress'; w.holdReason = null; }
      if (action === 'close') { w.status = 'closed'; w.closedAt = now().toISOString(); }
    }),
    assign: async (id, assigneeId) => {
      const person = PEOPLE.find((p) => p.userId === assigneeId);
      if (!person) throw invalid({ assigneeId: ['Choose someone who can do work on this asset.'] });
      return move(id, 'assign', (w) => { w.status = 'assigned'; w.assignee = person; });
    },
    withReason: async (id, action, reason) => {
      needReason(reason);
      return move(id, action, (w) => {
        if (action === 'hold') { w.status = 'on_hold'; w.holdReason = reason.trim(); }
        if (action === 'cancel') { w.status = 'cancelled'; w.cancelReason = reason.trim(); }
        if (action === 'reopen') { w.status = w.assignee ? 'assigned' : 'approved'; w.completedAt = null; w.closedAt = null; w.cancelReason = null; }
        w.notes = [...w.notes, { id: `n-${next++}`, text: `${action === 'hold' ? 'Put on hold' : action === 'cancel' ? 'Cancelled' : 'Reopened'}: ${reason.trim()}`, authorName: ME.name, at: now().toISOString() }];
      });
    },
    complete: async (id, note) => move(id, 'complete', (w) => {
      w.status = 'completed';
      w.completedAt = now().toISOString();
      w.completedByName = ME.name;
      if (note?.trim()) w.notes = [...w.notes, { id: `n-${next++}`, text: note.trim(), authorName: ME.name, at: now().toISOString() }];
    }),
    addChecklistItem: async (id, c) => {
      const w = find(id);
      if (!OPEN.includes(w.status)) throw new ApiError(409, `${w.number} is finished, so its checklist can't change.`);
      if (!c.text.trim()) throw invalid({ text: ['Describe the step.'] });
      w.checklist = [...w.checklist, item(`c-${next++}`, c.text.trim(), c.unit?.trim() || null)];
      return toWo(w);
    },
    tick: async (id, itemId, done, reading) => {
      const w = find(id);
      if (w.status !== 'in_progress') throw new ApiError(409, 'Start the work before ticking checklist steps.');
      const c = w.checklist.find((x) => x.id === itemId);
      if (!c) throw new ApiError(404, 'No checklist step has this id.');
      if (done && c.needsReading && reading === null) throw invalid({ reading: [`"${c.text}" needs a reading in ${c.unit} before it can be ticked.`] });
      Object.assign(c, { done, reading: done ? reading : null, doneByName: done ? ME.name : null, doneAt: done ? now().toISOString() : null });
      return toWo(w);
    },
    addNote: async (id, text) => {
      const w = find(id);
      if (!text.trim()) throw invalid({ text: ['Write the note first.'] });
      w.notes = [...w.notes, { id: `n-${next++}`, text: text.trim(), authorName: ME.name, at: now().toISOString() }];
      return toWo(w);
    },
    addLabour: async (id, minutes, note) => {
      const w = find(id);
      if (!Number.isInteger(minutes) || minutes < 1 || minutes > 24 * 60) throw invalid({ minutes: ['Use 1 to 1,440 minutes.'] });
      w.labour = [...w.labour, { id: `l-${next++}`, minutes, note: note?.trim() || null, byName: ME.name, at: now().toISOString() }];
      return toWo(w);
    },
    schedules: async (assetId) => clone(schedules.filter((s) => !assetId || s.assetId === assetId)),
    createSchedule: async (body) => {
      checkSchedule(body);
      const s = toSchedule(`s-${next++}`, body, 0);
      schedules = [...schedules, s];
      return clone(s);
    },
    updateSchedule: async (id, body) => {
      const old = schedules.find((s) => s.id === id);
      if (!old) throw new ApiError(404, 'No schedule has this id.');
      checkSchedule(body);
      const s = toSchedule(id, { ...body, firstDueOn: body.firstDueOn ?? old.nextDueOn }, old.openWorkOrders);
      schedules = schedules.map((x) => (x.id === id ? s : x));
      return clone(s);
    },
    deleteSchedule: async (id) => {
      const s = schedules.find((x) => x.id === id);
      if (!s) throw new ApiError(404, 'No schedule has this id.');
      if (s.openWorkOrders > 0) throw new ApiError(409, `"${s.title}" has ${s.openWorkOrders} open work order${s.openWorkOrders === 1 ? '' : 's'}. Close or cancel ${s.openWorkOrders === 1 ? 'it' : 'them'} first, or pause the schedule instead.`);
      schedules = schedules.filter((x) => x.id !== id);
    },
  };
}
