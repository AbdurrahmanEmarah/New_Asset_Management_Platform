import { render } from '@testing-library/react-native';
import { Text } from 'react-native';
import { ANDROID_CHANNEL_ID, PushProvider } from './PushProvider';

const mockRegister = jest.fn(async () => undefined);
const mockChannel = jest.fn(async () => null);
jest.mock('@/api/devices', () => ({ createDevicesApi: () => ({ register: mockRegister, remove: jest.fn() }) }));
jest.mock('@/auth/AuthProvider', () => ({
  useAuth: () => ({
    session: { status: 'signed-in', demo: false, user: { name: 'Sam' }, accessToken: 't', me: { userId: 'u-sam' } },
    config: { ok: true, apiUrl: 'http://x', issuer: 'http://x/realms/inventra', clientId: 'field-app' },
    signOut: jest.fn(),
  }),
}));
jest.mock('react-native/Libraries/Utilities/Platform', () => {
  const platform = { OS: 'android', Version: 34, select: (o: { android?: unknown; default?: unknown }) => o.android ?? o.default };
  return { __esModule: true, default: platform, ...platform };
});
jest.mock('expo-device', () => ({ isDevice: true }));
jest.mock('expo-constants', () => ({ __esModule: true, default: { expoConfig: { extra: { eas: { projectId: 'proj-1' } } } } }));
jest.mock('expo-router', () => ({ router: { push: jest.fn() } }));
jest.mock('expo-notifications', () => ({
  AndroidImportance: { HIGH: 4 },
  setNotificationHandler: jest.fn(),
  setNotificationChannelAsync: (...args: unknown[]) => mockChannel(...(args as [])),
  getPermissionsAsync: async () => ({ granted: true }),
  requestPermissionsAsync: async () => ({ granted: true }),
  getExpoPushTokenAsync: async () => ({ data: 'ExponentPushToken[abc]' }),
  getLastNotificationResponse: () => null,
  addNotificationResponseReceivedListener: () => ({ remove: jest.fn() }),
}));

async function appStart() {
  const app = await render(
    <PushProvider>
      <Text>app</Text>
    </PushProvider>,
  );
  for (let i = 0; i < 20 && mockRegister.mock.calls.length === 0; i++) await Promise.resolve();
  return app;
}

describe('PushProvider', () => {
  beforeEach(() => jest.clearAllMocks());

  it('registers the phone on every app start once signed in', async () => {
    const first = await appStart();
    await first.unmount();
    await appStart(); // the next start: a fresh provider
    expect(mockRegister).toHaveBeenCalledTimes(2);
    expect(mockRegister).toHaveBeenLastCalledWith({ token: 'ExponentPushToken[abc]', platform: 'android' });
  });

  it('creates the Android channel Backend sends to ("default")', async () => {
    await appStart();
    expect(ANDROID_CHANNEL_ID).toBe('default');
    expect(mockChannel).toHaveBeenCalledWith('default', expect.objectContaining({ name: 'Jobs' }));
  });
});
