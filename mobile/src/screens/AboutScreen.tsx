import MaterialCommunityIcons from '@expo/vector-icons/MaterialCommunityIcons';
import Constants from 'expo-constants';
import { useRouter } from 'expo-router';
import { Platform, Pressable, ScrollView, StyleSheet, View } from 'react-native';
import { useAuth } from '@/auth/AuthProvider';
import { usePush } from '@/notifications/PushProvider';
import { pushStatusText } from '@/notifications/push';
import { useOffline } from '@/offline/OfflineProvider';
import { useTheme } from '@/theme/ThemeProvider';
import { radiusLg, touchTarget } from '@/theme/tokens';
import { Button } from '@/ui/Button';
import { Screen } from '@/ui/Screen';
import { Text } from '@/ui/Text';

/** Version and build from app.json (the native build's own numbers when installed). */
export function appVersion(): { version: string; build: string } {
  const config = Constants.expoConfig;
  const version = config?.version ?? '0.0.0';
  const build = Platform.OS === 'ios' ? config?.ios?.buildNumber : config?.android?.versionCode?.toString();
  return { version, build: build ?? 'development' };
}

export function AboutScreen() {
  const router = useRouter();
  const { colors } = useTheme();
  const { config, session } = useAuth();
  const { status, signOut } = usePush();
  const { state } = useOffline();
  const { version, build } = appVersion();
  const waiting = state.pending.length;
  const host = config.ok ? config.apiUrl.replace(/^https?:\/\//, '') : 'Not set up';

  const rows: [string, string][] = [
    ['Version', version],
    ['Build', build],
    ['Server', session.status === 'signed-in' && session.demo ? 'Sample data (no server)' : host],
    ['Push notifications', pushStatusText(status)],
  ];

  return (
    <Screen>
      <View style={[styles.top, { borderBottomColor: colors.line }]}>
        <Pressable
          accessibilityRole="button"
          accessibilityLabel="Back"
          onPress={() => (router.canGoBack() ? router.back() : router.replace('/me'))}
          style={styles.iconButton}
        >
          <MaterialCommunityIcons name="chevron-left" size={28} color={colors.text} />
        </Pressable>
        <Text variant="strong">About</Text>
      </View>
      <ScrollView contentContainerStyle={styles.scroll}>
        <Text variant="title" accessibilityRole="header">
          Inventra Field
        </Text>
        <View style={[styles.card, { borderColor: colors.line, backgroundColor: colors.surface }]}>
          {rows.map(([label, value]) => (
            <View key={label} style={[styles.row, { borderTopColor: colors.lineSoft }]}>
              <Text color="muted" style={styles.label}>
                {label}
              </Text>
              <Text style={styles.value}>{value}</Text>
            </View>
          ))}
        </View>
        <Button
          variant="ghost"
          label="Sign out"
          onPress={() => void signOut()}
          disabledReason={waiting > 0 ? 'Send the changes saved on this phone before signing out, so they are not lost.' : null}
        />
      </ScrollView>
    </Screen>
  );
}

const styles = StyleSheet.create({
  top: { flexDirection: 'row', alignItems: 'center', gap: 4, paddingHorizontal: 8, paddingVertical: 4, borderBottomWidth: 1 },
  iconButton: { width: touchTarget, height: touchTarget, alignItems: 'center', justifyContent: 'center' },
  scroll: { padding: 16, gap: 16 },
  card: { borderWidth: 1, borderRadius: radiusLg, overflow: 'hidden' },
  row: { flexDirection: 'row', gap: 12, paddingHorizontal: 14, paddingVertical: 12, borderTopWidth: 1 },
  label: { width: 140 },
  value: { flex: 1 },
});
