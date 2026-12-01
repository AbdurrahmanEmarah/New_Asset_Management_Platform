import { createDevicesApi, type DevicesApi } from '@/api/devices';
import { pushStatusText, registerForPush, routeForLink, unregisterPush, type PushDeps } from './push';

function json(status: number, body: unknown) {
  return new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } });
}

const fakeDevices = (): DevicesApi & { register: jest.Mock; remove: jest.Mock } => ({
  register: jest.fn(async () => undefined),
  remove: jest.fn(async () => undefined),
});

function deps(overrides: Partial<PushDeps> = {}): PushDeps & { devices: ReturnType<typeof fakeDevices> } {
  return {
    projectId: 'proj-1',
    platform: 'android',
    isDevice: true,
    requestPermission: jest.fn(async () => true),
    getToken: jest.fn(async () => 'ExponentPushToken[abc]'),
    devices: fakeDevices(),
    ...overrides,
  } as PushDeps & { devices: ReturnType<typeof fakeDevices> };
}

describe('push registration', () => {
  it('registers the Expo push token with Notifications after permission', async () => {
    const d = deps();
    expect(await registerForPush(d)).toEqual({ state: 'registered', token: 'ExponentPushToken[abc]' });
    expect(d.getToken).toHaveBeenCalledWith('proj-1');
    expect(d.devices.register).toHaveBeenCalledWith({ token: 'ExponentPushToken[abc]', platform: 'android' });
  });

  it('skips quietly without a project id (no Expo account yet), and says so in settings', async () => {
    const d = deps({ projectId: null });
    const status = await registerForPush(d);
    expect(status).toEqual({ state: 'no-project' });
    expect(d.requestPermission).not.toHaveBeenCalled();
    expect(d.devices.register).not.toHaveBeenCalled();
    expect(pushStatusText(status)).toMatch(/not set up in this build yet/);
  });

  it('does nothing on the web or a simulator', async () => {
    expect(await registerForPush(deps({ platform: 'web' }))).toEqual({ state: 'not-a-phone' });
    expect(await registerForPush(deps({ isDevice: false }))).toEqual({ state: 'not-a-phone' });
  });

  it('respects a refused permission', async () => {
    const d = deps({ requestPermission: jest.fn(async () => false) });
    expect(await registerForPush(d)).toEqual({ state: 'denied' });
    expect(d.getToken).not.toHaveBeenCalled();
    expect(pushStatusText({ state: 'denied' })).toMatch(/turned off for Inventra/);
  });

  it('reports a failure plainly instead of crashing', async () => {
    const d = deps();
    d.devices.register.mockRejectedValueOnce(new Error('The server could not answer (error 503).'));
    expect(await registerForPush(d)).toEqual({ state: 'error', message: 'The server could not answer (error 503).' });
  });

  it('removes the token on sign-out, only when it was registered, and never blocks', async () => {
    const devices = fakeDevices();
    await unregisterPush({ state: 'no-project' }, devices);
    expect(devices.remove).not.toHaveBeenCalled();
    devices.remove.mockRejectedValueOnce(new Error('offline'));
    await expect(unregisterPush({ state: 'registered', token: 't1' }, devices)).resolves.toBeUndefined();
    expect(devices.remove).toHaveBeenCalledWith('t1');
  });
});

describe('devices api', () => {
  it('posts and deletes through the gateway', async () => {
    const fetchImpl = jest.fn(async () => json(200, {}));
    const api = createDevicesApi('http://x', () => 'tok', fetchImpl);
    await api.register({ token: 'ExponentPushToken[a b]', platform: 'ios' });
    await api.remove('ExponentPushToken[a b]');
    const [[url1, init1], [url2, init2]] = fetchImpl.mock.calls as unknown as [[string, RequestInit], [string, RequestInit]];
    expect([url1, init1.method, JSON.parse(init1.body as string)]).toEqual([
      'http://x/api/notifications/devices',
      'POST',
      { token: 'ExponentPushToken[a b]', platform: 'ios' },
    ]);
    expect([url2, init2.method]).toEqual(['http://x/api/notifications/devices/ExponentPushToken%5Ba%20b%5D', 'DELETE']);
  });
});

describe('tapping a notification', () => {
  it.each([
    ['/work-orders/wo-42', '/job/wo-42'],
    ['https://app.inventra.example/work-orders/wo-42?tab=parts', '/job/wo-42'],
    ['/workorders/wo-42', '/job/wo-42'],
    ['/assets/a-1', '/asset/a-1'],
    ['/reports', null],
    [undefined, null],
  ])('%s opens %s', (link, route) => {
    expect(routeForLink(link)).toBe(route);
  });
});
