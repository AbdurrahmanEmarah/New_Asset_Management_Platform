import AsyncStorage from '@react-native-async-storage/async-storage';
import { OfflineError } from '@/api/types';
import { isOpen, type MyJobsFilter, type WorkOrder, type WorkOrdersApi, type WorkOrderSummary } from '@/api/workorders';
import type { KeyValueStore } from '@/offline/queue';

const listKey = (filter: MyJobsFilter) => `inventra.field.jobs.${filter}`;
const jobKey = (id: string) => `inventra.field.job.${id}`;

export type MyJobs = {
  jobs: WorkOrderSummary[];
  /** Set when the server could not be reached and the copy saved on the phone is shown. */
  savedAt: string | null;
};

async function write(storage: KeyValueStore, key: string, value: unknown) {
  try {
    await storage.setItem(key, JSON.stringify(value));
  } catch {
    // Not being able to cache is not a reason to hide the data.
  }
}

async function read<T>(storage: KeyValueStore, key: string): Promise<T | null> {
  try {
    const raw = await storage.getItem(key);
    return raw ? (JSON.parse(raw) as T) : null;
  } catch {
    return null;
  }
}

/**
 * My jobs, with a copy kept on the phone so the list still opens without signal.
 * The open jobs' details are fetched in the background too, so they open offline later.
 */
export async function loadMyJobs(api: WorkOrdersApi, filter: MyJobsFilter, storage: KeyValueStore = AsyncStorage): Promise<MyJobs> {
  try {
    const jobs = await api.listMine(filter);
    await write(storage, listKey(filter), { jobs, savedAt: new Date().toISOString() });
    void prefetch(api, jobs, storage);
    return { jobs, savedAt: null };
  } catch (error) {
    if (!(error instanceof OfflineError)) throw error;
    const cached = await read<MyJobs>(storage, listKey(filter));
    if (!cached) throw new OfflineError('No connection, and no jobs are saved on this phone yet. Find signal and try again.');
    return cached;
  }
}

async function prefetch(api: WorkOrdersApi, jobs: WorkOrderSummary[], storage: KeyValueStore) {
  for (const j of jobs.filter((x) => isOpen(x.status)).slice(0, 30)) {
    try {
      const full = await api.get(j.id);
      if (full) await write(storage, jobKey(j.id), full);
    } catch {
      return; // Lost signal: stop; the next refresh tries again.
    }
  }
}

/** One job, from the server or (without signal) from the copy saved on the phone. */
export async function loadJob(api: WorkOrdersApi, id: string, storage: KeyValueStore = AsyncStorage): Promise<WorkOrder | null> {
  try {
    const job = await api.get(id);
    if (job) await write(storage, jobKey(id), job);
    return job;
  } catch (error) {
    if (!(error instanceof OfflineError)) throw error;
    const cached = await read<WorkOrder>(storage, jobKey(id));
    if (!cached) throw new OfflineError('No connection, and this job is not saved on this phone. Find signal and try again.');
    return cached;
  }
}
