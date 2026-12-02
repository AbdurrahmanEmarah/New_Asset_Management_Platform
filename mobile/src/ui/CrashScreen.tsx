import { Pressable, ScrollView, StyleSheet, Text, View } from 'react-native';
import { dark, radiusLg, touchTarget } from '@/theme/tokens';

/**
 * Shown when a screen crashes (Expo Router's ErrorBoundary in app/_layout.tsx).
 * It can't rely on the theme or fonts (they may be what failed), so it uses the Control Room tokens directly.
 * Changes saved on the phone are kept: they live in storage, not on the screen.
 */
export function CrashScreen({ error, onRestart }: { error: Error; onRestart: () => void }) {
  return (
    <View style={[styles.root, { backgroundColor: dark.bg }]}>
      <ScrollView contentContainerStyle={styles.body}>
        <Text accessibilityRole="header" style={[styles.title, { color: dark.text }]}>
          Something went wrong
        </Text>
        <Text style={[styles.text, { color: dark.muted }]}>
          The app hit a problem and stopped this screen. Your changes saved on this phone are safe. Restart to carry on.
        </Text>
        <Text selectable style={[styles.detail, { color: dark.muted, borderColor: dark.line }]}>
          {error.message || String(error)}
        </Text>
        <Pressable
          accessibilityRole="button"
          accessibilityLabel="Restart"
          onPress={onRestart}
          style={[styles.button, { backgroundColor: dark.action }]}
        >
          <Text style={[styles.buttonText, { color: dark.onAction }]}>Restart</Text>
        </Pressable>
      </ScrollView>
    </View>
  );
}

const styles = StyleSheet.create({
  root: { flex: 1 },
  body: { flexGrow: 1, justifyContent: 'center', padding: 24, gap: 16 },
  title: { fontSize: 24, fontWeight: '800' },
  text: { fontSize: 16, lineHeight: 22 },
  detail: { fontSize: 13, fontFamily: 'monospace', borderWidth: 1, borderRadius: radiusLg, padding: 12 },
  button: { minHeight: touchTarget, borderRadius: radiusLg, alignItems: 'center', justifyContent: 'center' },
  buttonText: { fontSize: 16, fontWeight: '700' },
});
