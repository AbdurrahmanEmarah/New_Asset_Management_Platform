/** In-memory notifications shaped like the contract, for tests and the demo. */
import { ApiError } from '../../../../shared/api/http';
import type { AppNotification, NotificationsApi } from './notifications';

const SEEDS: AppNotification[] = [
  { id: 'n1', at: '2026-11-29T11:30:00Z', kind: 'assigned', title: 'WO-000002 was assigned to you', body: 'Condenser fan 2 vibration high · HVAC-000417', link: '/work-orders/wo2', read: false },
  { id: 'n2', at: '2026-11-29T08:00:00Z', kind: 'overdue', title: 'WO-000003 is overdue', body: 'Quarterly chiller service was due 25 Nov 2026.', link: '/work-orders/wo3', read: false },
  { id: 'n4', at: '2026-11-29T07:00:00Z', kind: 'low_stock', title: 'V-belt A42 is low in HQ main store', body: '3 left; the minimum is 4.', link: '/inventory/stock?low=1', read: true },
  { id: 'n3', at: '2026-11-27T09:00:00Z', kind: 'status_changed', title: 'WO-000005 was completed', body: 'Replace thermostat · Yusuf Rahman', link: '/work-orders/wo5', read: true },
];

export function createDemoNotificationsApi(options: { empty?: boolean } = {}): NotificationsApi {
  let items: AppNotification[] = options.empty ? [] : structuredClone(SEEDS);
  return {
    list: async (pageSize = 20, unreadOnly = false) => {
      const rows = items.filter((n) => !unreadOnly || !n.read);
      return { items: structuredClone(rows.slice(0, pageSize)), total: rows.length, unread: items.filter((n) => !n.read).length, page: 1, pageSize };
    },
    markRead: async (id) => {
      const n = items.find((x) => x.id === id);
      if (!n) throw new ApiError(404, 'No notification has this id.');
      n.read = true;
      return structuredClone(n);
    },
    markAllRead: async () => {
      const marked = items.filter((n) => !n.read).length;
      items = items.map((n) => ({ ...n, read: true }));
      return { marked };
    },
  };
}
