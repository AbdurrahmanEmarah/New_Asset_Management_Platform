import Constants from 'expo-constants';
import * as Device from 'expo-device';
import * as Notifications from 'expo-notifications';
import { AndroidImportance } from 'expo-notifications';
import { router } from 'expo-router';
import { createContext, useContext, useEffect, useMemo, useRef, useState, type ReactNode } from 'react';
import { Platform } from 'react-native';
import { createDevicesApi } from '@/api/devices';
import { useAuth } from '@/auth/AuthProvider';
import { registerForPush, routeForLink, unregisterPush, type PushStatus } from './push';

// A notification that arrives while the app is open still shows as a banner.
Notifications.setNotificationHandler({
  handleNotification: async () => ({ shouldShowBanner: true, shouldShowList: true, shouldPlaySound: false, shouldSetBadge: false }),
});

/** Backend's pushes name this channel (channelId "default"). */
export const ANDROID_CHANNEL_ID = 'default';

/** The EAS project id, once `eas init` has written it into app.json (extra.eas.projectId). */
export function easProjectId(): string | null {
  const fromConfig = (Constants.expoConfig?.extra as { eas?: { projectId?: string } } | undefined)?.eas?.projectId;
  return fromConfig ?? Constants.easConfig?.projectId ?? null;
}

type PushValue = {
  status: PushStatus;
  /** Signs out after telling Notifications to stop sending to this phone. */
  signOut: () => Promise<void>;
};

const PushContext = createContext<PushValue | null>(null);

export function PushProvider({ children }: { children: ReactNode }) {
  const { session, config, signOut } = useAuth();
  const [status, setStatus] = useState<PushStatus>({ state: 'off' });
  const registeredFor = useRef<string | null>(null);
  const handledTap = useRef<string | null>(null);

  const signedIn = session.status === 'signed-in';
  const demo = signedIn && session.demo;
  const accessToken = signedIn ? session.accessToken : '';
  const who = signedIn ? (session.me?.userId ?? session.user.name) : null;
  const apiUrl = config.ok ? config.apiUrl : null;
  const devices = useMemo(() => (apiUrl && accessToken ? createDevicesApi(apiUrl, () => accessToken) : null), [apiUrl, accessToken]);

  // On every app start once signed in (and again if another person signs in): permission, the Expo push token,
  // then POST /devices. Backend refreshes the person's site audiences on each registration, so this is not
  // skipped on later starts; the guard below only stops repeats within one run (e.g. a token refresh).
  useEffect(() => {
    if (!signedIn || demo || !devices || !who || registeredFor.current === who) return;
    registeredFor.current = who;
    let active = true;
    registerForPush({
      projectId: easProjectId(),
      platform: Platform.OS,
      isDevice: Device.isDevice,
      requestPermission: async () => {
        if (Platform.OS === 'android') {
          // Backend sends with channelId "default".
          await Notifications.setNotificationChannelAsync(ANDROID_CHANNEL_ID, { name: 'Jobs', importance: AndroidImportance.HIGH });
        }
        const current = await Notifications.getPermissionsAsync();
        if (current.granted) return true;
        return (await Notifications.requestPermissionsAsync()).granted;
      },
      getToken: async (projectId) => (await Notifications.getExpoPushTokenAsync({ projectId })).data,
      devices,
    }).then((s) => {
      if (active) setStatus(s);
    });
    return () => {
      active = false;
    };
  }, [signedIn, demo, devices, who]);

  // A tapped notification opens its job (also when the tap started the app).
  useEffect(() => {
    if (!signedIn || Platform.OS === 'web') return;
    const open = (response: Notifications.NotificationResponse | null) => {
      if (!response) return;
      const id = response.notification.request.identifier;
      if (handledTap.current === id) return;
      handledTap.current = id;
      const route = routeForLink(response.notification.request.content.data?.link);
      if (route) router.push(route as never);
    };
    open(Notifications.getLastNotificationResponse());
    const subscription = Notifications.addNotificationResponseReceivedListener(open);
    return () => subscription.remove();
  }, [signedIn]);

  const value = useMemo<PushValue>(
    () => ({
      status: demo ? { state: 'off' } : status,
      signOut: async () => {
        await unregisterPush(status, devices);
        registeredFor.current = null;
        setStatus({ state: 'off' });
        signOut();
      },
    }),
    [status, demo, devices, signOut],
  );

  return <PushContext.Provider value={value}>{children}</PushContext.Provider>;
}

/** Push status and a sign-out that unregisters this phone. Outside the provider (tests), push is simply off. */
export function usePush(): PushValue {
  const { signOut } = useAuth();
  return useContext(PushContext) ?? { status: { state: 'off' }, signOut: async () => signOut() };
}
