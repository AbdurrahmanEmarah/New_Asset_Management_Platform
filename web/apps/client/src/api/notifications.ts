/**
 * In-app notifications (docs/contracts/notifications.openapi.json, Backend). Gateway prefix
 * /api/notifications; the service's own paths start with /notifications.
 */
import { createHttp, type TokenSource } from '../../../../shared/api/http';

export type NotificationKind = 'assigned' | 'status_changed' | 'overdue' | 'low_stock';

export interface AppNotification {
  id: string;
  at: string;
  kind: NotificationKind | string;
  title: string;
  body: string;
  /** A path in this app, e.g. /work-orders/{id}. */
  link: string;
  read: boolean;
}

export interface NotificationPage { items: AppNotification[]; total: number; unread: number; page: number; pageSize: number }

export interface NotificationsApi {
  list(pageSize?: number, unreadOnly?: boolean): Promise<NotificationPage>;
  markRead(id: string): Promise<AppNotification>;
  markAllRead(): Promise<{ marked: number }>;
}

export function createNotificationsApi(gatewayUrl: string, getToken: TokenSource): NotificationsApi {
  const request = createHttp(`${gatewayUrl.replace(/\/$/, '')}/api/notifications/notifications`, getToken);
  return {
    list: (pageSize = 20, unreadOnly = false) => request(`?pageSize=${pageSize}${unreadOnly ? '&unreadOnly=true' : ''}`),
    markRead: (id) => request(`/${id}/read`, { method: 'POST' }),
    markAllRead: () => request('/read-all', { method: 'POST' }),
  };
}
