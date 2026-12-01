import type { DevicePlatform, DevicesApi } from '@/api/devices';

/** Where push stands on this phone, as the Me screen explains it. */
export type PushStatus =
  | { state: 'off' }
  | { state: 'no-project' }
  | { state: 'not-a-phone' }
  | { state: 'denied' }
  | { state: 'registered'; token: string }
  | { state: 'error'; message: string };

/** What registration needs from the phone; the real ones are in PushProvider, fakes in tests. */
export type PushDeps = {
  /** The EAS project id (set by `eas init`), or null before the app has one. */
  projectId: string | null;
  platform: string;
  isDevice: boolean;
  requestPermission: () => Promise<boolean>;
  getToken: (projectId: string) => Promise<string>;
  devices: DevicesApi;
};

/**
 * After sign-in: asks for permission and registers this phone's Expo push token with Notifications.
 * Without a project id (no Expo account yet) it stops quietly; the Me screen says why.
 */
export async function registerForPush(deps: PushDeps): Promise<PushStatus> {
  if (!deps.projectId) return { state: 'no-project' };
  if (!deps.isDevice || (deps.platform !== 'ios' && deps.platform !== 'android')) return { state: 'not-a-phone' };
  try {
    if (!(await deps.requestPermission())) return { state: 'denied' };
    const token = await deps.getToken(deps.projectId);
    await deps.devices.register({ token, platform: deps.platform as DevicePlatform });
    return { state: 'registered', token };
  } catch (error) {
    return { state: 'error', message: error instanceof Error ? error.message : String(error) };
  }
}

/** Before sign-out: this phone should stop getting the person's notifications. Never blocks sign-out. */
export async function unregisterPush(status: PushStatus, devices: DevicesApi | null): Promise<void> {
  if (status.state !== 'registered' || !devices) return;
  try {
    await devices.remove(status.token);
  } catch {
    // Signed out anyway; the server drops tokens that Expo reports as gone.
  }
}

/** A sentence for the Me screen. */
export function pushStatusText(status: PushStatus): string {
  switch (status.state) {
    case 'off':
      return 'Push notifications are not used with sample data.';
    case 'no-project':
      return 'Push notifications are not set up in this build yet (it has no Expo project). See mobile/RELEASE.md.';
    case 'not-a-phone':
      return 'Push notifications work in the phone app only.';
    case 'denied':
      return 'Notifications are turned off for Inventra. Turn them on in your phone’s Settings to hear about new jobs.';
    case 'registered':
      return 'On: you get a notification when a job is assigned to you or changes.';
    case 'error':
      return `Could not turn on push notifications: ${status.message}`;
  }
}

/**
 * Where a tapped notification goes. The server sends a web-style link to the work order
 * ("/work-orders/{id}", sometimes a full URL); the app's job screen is /job/{id}.
 */
export function routeForLink(link: unknown): string | null {
  if (typeof link !== 'string') return null;
  const path = link.replace(/^[a-z]+:\/\/[^/]+/i, '').split(/[?#]/)[0] ?? '';
  const job = /^\/work-?orders\/([^/]+)\/?$/i.exec(path);
  if (job) return `/job/${decodeURIComponent(job[1]!)}`;
  const asset = /^\/assets\/([^/]+)\/?$/i.exec(path);
  if (asset) return `/asset/${decodeURIComponent(asset[1]!)}`;
  return null;
}
