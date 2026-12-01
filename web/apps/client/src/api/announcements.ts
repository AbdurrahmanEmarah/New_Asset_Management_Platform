/** Platform announcements for this company (Tenancy GET /announcements/current). Gateway prefix /api/tenancy. */
import { createHttp, queryString, type TokenSource } from '../../../../shared/api/http';

export interface CurrentAnnouncement { id: string; title: string; message: string; level: 'info' | 'warn' | string; startsAt: string; endsAt: string | null }
export interface AnnouncementsApi {
  /** clientId: only for platform support inside a client's workspace. */
  current(clientId?: string | null): Promise<CurrentAnnouncement[]>;
}

export function createAnnouncementsApi(gatewayUrl: string, getToken: TokenSource): AnnouncementsApi {
  const request = createHttp(`${gatewayUrl.replace(/\/$/, '')}/api/tenancy`, getToken);
  return { current: (clientId) => request(`/announcements/current${queryString({ clientId })}`) };
}

export const DISMISSED_KEY = 'inventra.dismissedAnnouncements';

/** Ids this browser has dismissed. Storage can be missing or blocked, so every access is guarded. */
export function readDismissed(): string[] {
  try {
    const raw = window.localStorage.getItem(DISMISSED_KEY);
    const ids: unknown = raw ? JSON.parse(raw) : [];
    return Array.isArray(ids) ? ids.filter((x): x is string => typeof x === 'string') : [];
  } catch {
    return [];
  }
}

export function storeDismissed(ids: string[]): void {
  try {
    window.localStorage.setItem(DISMISSED_KEY, JSON.stringify(ids.slice(-50)));
  } catch {
    // Private windows and blocked storage: the banner simply comes back next time.
  }
}
