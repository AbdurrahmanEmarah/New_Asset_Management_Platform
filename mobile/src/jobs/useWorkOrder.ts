import { useState } from 'react';
import { workOrderOf } from '@/api/types';
import type { ActionOption, WorkOrder, WorkOrderChange } from '@/api/workorders';
import { useAuth } from '@/auth/AuthProvider';
import { useLoad, type Loadable } from '@/hooks';
import { useOffline } from '@/offline/OfflineProvider';
import type { Conflict } from '@/offline/queue';
import { loadJob } from './repository';
import { applyChanges, localActions } from './workorder';

/**
 * One work order as the technician sees it, with their changes applied straight away.
 * Each change is saved on the phone first and sent in order by the offline queue.
 */
export function useWorkOrder(id: string): {
  load: Loadable<WorkOrder | null>;
  reload: () => void;
  job: WorkOrder | null;
  /** The server's `actions`, or (while changes to this job are waiting on the phone) the phone's own view. */
  actions: ActionOption[];
  /** True while changes to this job are saved on the phone but not sent yet. */
  waiting: boolean;
  /** Changes to this job the server refused, to review. */
  conflicts: Conflict[];
  change: (change: WorkOrderChange) => Promise<void>;
} {
  const { workorders } = useAuth();
  const { state, saveChange } = useOffline();
  // The job's own moves, ticks, notes and labour (part lines are loaded separately, by Inventory).
  const pendingHere = state.pending.filter((p) => p.change.kind.startsWith('wo.') && workOrderOf(p.change) === id);
  // Reload when changes to this job have been sent, so the server's copy (and its actions) are current.
  const [load, reload] = useLoad(() => (workorders ? loadJob(workorders, id) : Promise.resolve(null)), [id, workorders, pendingHere.length]);
  // Changes made on this screen stay applied on top of the copy that was loaded when they were made.
  const [made, setMade] = useState<{ base: WorkOrder | null | undefined; changes: WorkOrderChange[] }>({ base: undefined, changes: [] });

  const server = load.data ?? null;
  const ownChanges = made.base === load.data ? made.changes : [];
  const job = server ? applyChanges(server, [...pendingHere.map((p) => p.change), ...ownChanges]) : null;
  const waiting = pendingHere.length > 0 || ownChanges.length > 0;

  return {
    load,
    reload,
    job,
    actions: job ? (waiting ? localActions(job) : job.actions) : [],
    waiting,
    conflicts: state.conflicts.filter((c) => workOrderOf(c.change) === id),
    change: async (c) => {
      setMade((m) => ({ base: load.data, changes: m.base === load.data ? [...m.changes, c] : [c] }));
      await saveChange(c);
    },
  };
}
