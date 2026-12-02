import { localActions } from '@/jobs/workorder';
import { NotFoundError, RefusedError } from './http';
import { OfflineError } from './types';
import { isOpen, type ChecklistItem, type MyJobsFilter, type RaiseRequest, type WorkOrder, type WorkOrderChange, type WorkOrdersApi } from './workorders';

const step = (id: string, text: string, done = false, unit: string | null = null, reading: number | null = null): ChecklistItem => ({
  id,
  text,
  unit,
  done,
  reading,
  doneByName: done ? 'Sam Field' : null,
  doneAt: done ? '2026-11-28T09:00:00Z' : null,
  needsReading: unit !== null,
});

function workOrder(w: Omit<WorkOrder, 'siteId' | 'actions' | 'notes' | 'labour' | 'labourMinutes' | 'holdReason' | 'completedAt' | 'completedByName' | 'assignee' | 'requesterName' | 'updatedAt' | 'description'> & Partial<WorkOrder>): WorkOrder {
  const full: WorkOrder = {
    description: '',
    notes: [],
    labour: [],
    labourMinutes: 0,
    holdReason: null,
    completedAt: null,
    completedByName: null,
    assignee: { userId: 'u-sam', name: 'Sam Field' },
    siteId: 'site-tower-b',
    requesterName: 'Planner',
    updatedAt: '2026-11-28T09:00:00Z',
    actions: [],
    ...w,
  };
  return { ...full, actions: localActions(full) };
}

export const sampleWorkOrders: WorkOrder[] = [
  workOrder({
    id: 'wo-1',
    number: 'WO-000101',
    title: 'Fire pump FP-1 fails to start on test',
    status: 'in_progress',
    priority: 'urgent',
    asset: { id: 'a-102', tag: 'INV-00102', name: 'Fire pump FP-1' },
    dueOn: '2026-11-27',
    overdue: true,
    checklist: [step('c1', 'Check the controller for alarms', true), step('c2', 'Test the jockey pump'), step('c3', 'Run a manual start test')],
  }),
  workOrder({
    id: 'wo-2',
    number: 'WO-000102',
    title: 'Condenser fan 2 vibration high',
    description: 'Reported by the night shift: loud rattle from the roof.',
    status: 'assigned',
    priority: 'high',
    asset: { id: 'a-417', tag: 'INV-00417', name: 'Chiller CH-2' },
    dueOn: '2026-12-02',
    overdue: false,
    checklist: [
      step('c1', 'Isolate power and lock out'),
      step('c2', 'Inspect fan 2 mounts and blades'),
      step('c3', 'Measure vibration after the fix', false, 'mm/s'),
      step('c4', 'Restore power and run for 10 minutes'),
    ],
  }),
  workOrder({
    id: 'wo-3',
    number: 'WO-000103',
    title: 'Quarterly service: Chiller CH-3',
    status: 'on_hold',
    holdReason: 'Waiting for a refrigerant delivery.',
    priority: 'normal',
    asset: { id: 'a-418', tag: 'INV-00418', name: 'Chiller CH-3' },
    dueOn: '2026-12-10',
    overdue: false,
    checklist: [step('c1', 'Check refrigerant pressure', false, 'bar'), step('c2', 'Clean the condenser coil')],
  }),
];

/** Sample Work Orders API kept in memory, with the same rules the server enforces. */
export class MockWorkOrdersApi implements WorkOrdersApi {
  private items: WorkOrder[];
  private counter = 200;
  online = true;
  /** Simulates a client whose asset copies haven't arrived yet (409 on raise). */
  assetsLoading = false;
  private readonly latency: number;

  constructor(options: { latency?: number } = {}) {
    this.items = structuredClone(sampleWorkOrders);
    this.latency = options.latency ?? 300;
  }

  setOnline(online: boolean) {
    this.online = online;
  }

  isOnline() {
    return this.online;
  }

  private async wait() {
    if (this.latency > 0) await new Promise((r) => setTimeout(r, this.latency));
    if (!this.online) throw new OfflineError();
  }

  async listMine(filter: MyJobsFilter) {
    await this.wait();
    const mine = this.items.filter((w) => w.assignee?.userId === 'u-sam');
    return structuredClone(filter === 'overdue' ? mine.filter((w) => w.overdue && isOpen(w.status)) : mine.filter((w) => isOpen(w.status)));
  }

  async get(id: string) {
    await this.wait();
    return structuredClone(this.items.find((w) => w.id === id) ?? null);
  }

  async raise(r: RaiseRequest) {
    await this.wait();
    if (this.assetsLoading) throw new RefusedError('The assets are still being loaded. Try again in a few seconds.', 409);
    if (!r.title.trim()) throw new RefusedError('Say what is wrong in a few words.', 400);
    const wo = workOrder({
      id: `wo-${++this.counter}`,
      number: `WO-000${this.counter}`,
      title: r.title,
      description: r.description,
      status: 'requested',
      priority: r.priority,
      asset: { id: r.assetId, tag: r.assetId, name: '' },
      dueOn: null,
      overdue: false,
      checklist: [],
      assignee: null,
      requesterName: 'Sam Field',
    });
    this.items.push(wo);
    return structuredClone(wo);
  }

  async send(change: WorkOrderChange) {
    await this.wait();
    const wo = this.items.find((w) => w.id === change.workOrderId);
    if (!wo) throw new NotFoundError(`Work order ${change.number} is no longer visible to you.`);
    const reasonFor = (action: string) => localActions(wo).find((a) => a.action === action)?.cannotReason ?? null;
    const refuse = (sentence: string | null) => {
      if (sentence) throw new RefusedError(sentence, 409);
    };
    switch (change.kind) {
      case 'wo.start':
        refuse(reasonFor('start'));
        wo.status = 'in_progress';
        break;
      case 'wo.hold':
        refuse(reasonFor('hold'));
        wo.status = 'on_hold';
        wo.holdReason = change.reason;
        break;
      case 'wo.resume':
        refuse(reasonFor('resume'));
        wo.status = 'in_progress';
        wo.holdReason = null;
        break;
      case 'wo.complete':
        refuse(reasonFor('complete'));
        wo.status = 'completed';
        wo.completedByName = 'Sam Field';
        break;
      case 'wo.tick': {
        refuse(wo.status === 'in_progress' ? null : 'Start the job before ticking its checklist.');
        const item = wo.checklist.find((s) => s.id === change.itemId);
        if (!item) throw new NotFoundError('This checklist step was removed.');
        if (change.done && item.unit && change.reading === null) throw new RefusedError(`Enter the reading in ${item.unit} to tick this step.`, 400);
        Object.assign(item, { done: change.done, reading: change.done ? change.reading : null, doneByName: change.done ? 'Sam Field' : null });
        break;
      }
      case 'wo.note':
        wo.notes.push({ id: `n${wo.notes.length + 1}`, text: change.text, authorName: 'Sam Field', at: new Date().toISOString() });
        break;
      case 'wo.labour':
        wo.labour.push({ id: `l${wo.labour.length + 1}`, minutes: change.minutes, note: change.note, byName: 'Sam Field', at: new Date().toISOString() });
        wo.labourMinutes += change.minutes;
        break;
    }
    wo.actions = localActions(wo);
    return structuredClone(wo);
  }

  /** Tests: someone in the office changes the job. */
  officeSets(id: string, patch: Partial<WorkOrder>) {
    const wo = this.items.find((w) => w.id === id)!;
    Object.assign(wo, patch);
    wo.actions = localActions(wo);
  }
}
