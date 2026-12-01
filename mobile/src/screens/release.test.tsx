import { existsSync, readFileSync } from 'node:fs';
import { join } from 'node:path';
import { fireEvent, render, screen } from '@testing-library/react-native';
import { renderScreen } from '@/test-utils';
import { CrashScreen } from '@/ui/CrashScreen';
import { AboutScreen } from './AboutScreen';

const mockSignOut = jest.fn(async () => undefined);
jest.mock('@/notifications/PushProvider', () => ({
  usePush: () => ({ status: { state: 'no-project' }, signOut: mockSignOut }),
}));
jest.mock('@/auth/AuthProvider', () => ({
  useAuth: () => ({
    config: { ok: true, issuer: 'https://login.example.com/realms/inventra', clientId: 'field-app', apiUrl: 'https://api.acme.example' },
    session: { status: 'signed-in', demo: false, user: { name: 'Sam' }, accessToken: 't' },
  }),
}));
jest.mock('expo-router', () => ({ useRouter: () => ({ back: jest.fn(), canGoBack: () => true, replace: jest.fn() }) }));
jest.mock('expo-constants', () => ({
  __esModule: true,
  default: { expoConfig: { version: '1.0.0', ios: { buildNumber: '1' }, android: { versionCode: 1 } } },
}));

const root = join(__dirname, '../..');
const appJson = JSON.parse(readFileSync(join(root, 'app.json'), 'utf8')).expo;
const easJson = JSON.parse(readFileSync(join(root, 'eas.json'), 'utf8'));

describe('release configuration', () => {
  it('names the app, versions it and sets the placeholder bundle id', () => {
    expect(appJson.name).toBe('Inventra Field');
    expect(appJson.version).toBe('1.0.0');
    expect(appJson.ios.bundleIdentifier).toBe('app.inventra.field');
    expect(appJson.ios.buildNumber).toBe('1');
    expect(appJson.android.package).toBe('app.inventra.field');
    expect(appJson.android.versionCode).toBe(1);
  });

  it('points at icon and splash files that exist', () => {
    const splash = appJson.plugins.find((p: unknown) => Array.isArray(p) && p[0] === 'expo-splash-screen')[1];
    const files = [appJson.icon, appJson.android.adaptiveIcon.foregroundImage, appJson.android.adaptiveIcon.monochromeImage, splash.image, splash.dark.image, appJson.web.favicon];
    for (const f of files) expect(existsSync(join(root, f))).toBe(true);
    // Field Kit light and Control Room dark backgrounds, from the tokens.
    expect([splash.backgroundColor, splash.dark.backgroundColor]).toEqual(['#fbfbf8', '#0f1216']);
  });

  it('has development, preview (APK) and production build profiles with the API and sign-in settings', () => {
    expect(Object.keys(easJson.build)).toEqual(expect.arrayContaining(['development', 'preview', 'production']));
    expect(easJson.build.preview.android.buildType).toBe('apk');
    for (const name of ['development', 'preview', 'production']) {
      expect(easJson.build[name].env).toEqual(expect.objectContaining({ EXPO_PUBLIC_API_URL: expect.any(String), EXPO_PUBLIC_AUTH_ISSUER: expect.any(String) }));
    }
  });

  it('needs no Expo account: there is no project id until `eas init` adds one', () => {
    expect(appJson.extra?.eas?.projectId).toBeUndefined();
  });
});

describe('About', () => {
  it('shows the version, build, server and push status, and signs out', async () => {
    await renderScreen(<AboutScreen />);
    expect(screen.getByText('1.0.0')).toBeOnTheScreen();
    expect(screen.getByText('1')).toBeOnTheScreen();
    expect(screen.getByText('api.acme.example')).toBeOnTheScreen();
    expect(screen.getByText(/not set up in this build yet/)).toBeOnTheScreen();
    await fireEvent.press(screen.getByRole('button', { name: 'Sign out' }));
    expect(mockSignOut).toHaveBeenCalled();
  });
});

describe('Crash screen', () => {
  it('explains the problem and restarts', async () => {
    const onRestart = jest.fn();
    await render(<CrashScreen error={new Error('Cannot read properties of undefined')} onRestart={onRestart} />);
    expect(screen.getByText('Something went wrong')).toBeOnTheScreen();
    expect(screen.getByText(/changes saved on this phone are safe/)).toBeOnTheScreen();
    expect(screen.getByText('Cannot read properties of undefined')).toBeOnTheScreen();
    await fireEvent.press(screen.getByRole('button', { name: 'Restart' }));
    expect(onRestart).toHaveBeenCalled();
  });
});
