import { DMMono_400Regular, DMMono_500Medium } from '@expo-google-fonts/dm-mono';
import {
  PublicSans_400Regular,
  PublicSans_500Medium,
  PublicSans_700Bold,
  PublicSans_800ExtraBold,
} from '@expo-google-fonts/public-sans';
import { useFonts } from 'expo-font';
import { Stack, type ErrorBoundaryProps } from 'expo-router';
import { StatusBar } from 'expo-status-bar';
import { SafeAreaProvider } from 'react-native-safe-area-context';
import { useMemo, type ReactNode } from 'react';
import { AuthProvider, useAuth } from '@/auth/AuthProvider';
import { PushProvider } from '@/notifications/PushProvider';
import { OfflineProvider } from '@/offline/OfflineProvider';
import { createSender } from '@/offline/send';
import { ThemeProvider, useTheme } from '@/theme/ThemeProvider';
import { CrashScreen } from '@/ui/CrashScreen';

export default function RootLayout() {
  // If the fonts fail to load the app still runs, in the system font.
  useFonts({
    PublicSans_400Regular,
    PublicSans_500Medium,
    PublicSans_700Bold,
    PublicSans_800ExtraBold,
    DMMono_400Regular,
    DMMono_500Medium,
  });
  return (
    <SafeAreaProvider>
      <ThemeProvider>
        <AuthProvider>
          <PushProvider>
            <SignedInQueue>
              <RootStack />
            </SignedInQueue>
          </PushProvider>
        </AuthProvider>
      </ThemeProvider>
    </SafeAreaProvider>
  );
}

/** The offline queue sends with the signed-in person's APIs (sample APIs in demo mode). */
/** A screen that crashes shows this instead of a blank app; Restart renders it again. */
export function ErrorBoundary({ error, retry }: ErrorBoundaryProps) {
  return <CrashScreen error={error} onRestart={() => void retry()} />;
}

function SignedInQueue({ children }: { children: ReactNode }) {
  const { assets, workorders, inventory } = useAuth();
  const send = useMemo(() => createSender({ workorders, assets, inventory }), [assets, workorders, inventory]);
  return <OfflineProvider send={send}>{children}</OfflineProvider>;
}

function RootStack() {
  const { colors, resolved } = useTheme();
  const { session } = useAuth();
  const signedIn = session.status === 'signed-in';
  return (
    <>
      <StatusBar style={resolved === 'dark' ? 'light' : 'dark'} />
      <Stack screenOptions={{ headerShown: false, contentStyle: { backgroundColor: colors.bg } }}>
        <Stack.Protected guard={signedIn}>
          <Stack.Screen name="(tabs)" />
          <Stack.Screen name="job/[id]/index" />
          <Stack.Screen name="job/[id]/complete" />
          <Stack.Screen name="asset/[id]" />
          <Stack.Screen name="part/[id]" />
          <Stack.Screen name="about" />
        </Stack.Protected>
        <Stack.Protected guard={!signedIn}>
          <Stack.Screen name="sign-in" />
        </Stack.Protected>
        <Stack.Screen name="auth/callback" />
      </Stack>
    </>
  );
}
