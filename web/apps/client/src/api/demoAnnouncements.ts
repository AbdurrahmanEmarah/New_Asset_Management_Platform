/** Announcements shaped like the contract, for tests and the demo. */
import type { AnnouncementsApi, CurrentAnnouncement } from './announcements';

const SEEDS: CurrentAnnouncement[] = [
  { id: 'an2', title: 'New: reports and exports', message: 'Reports are now in the top menu, with CSV and Excel downloads.', level: 'info', startsAt: '2026-11-30T00:00:00Z', endsAt: null },
  { id: 'an1', title: 'Planned maintenance on Saturday', message: 'Inventra is read-only from 02:00 to 03:00 UTC on 6 December.', level: 'warn', startsAt: '2026-12-01T00:00:00Z', endsAt: '2026-12-06T04:00:00Z' },
];

export function createDemoAnnouncementsApi(options: { none?: boolean } = {}): AnnouncementsApi {
  return { current: async () => (options.none ? [] : structuredClone(SEEDS)) };
}
