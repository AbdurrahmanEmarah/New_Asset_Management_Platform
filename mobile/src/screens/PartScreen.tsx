import MaterialCommunityIcons from '@expo/vector-icons/MaterialCommunityIcons';
import { useLocalSearchParams, useRouter } from 'expo-router';
import { Pressable, ScrollView, StyleSheet, View } from 'react-native';
import { formatQuantity } from '@/api/inventory';
import { useAuth } from '@/auth/AuthProvider';
import { useLoad } from '@/hooks';
import { useTheme } from '@/theme/ThemeProvider';
import { radiusLg, touchTarget } from '@/theme/tokens';
import { Button } from '@/ui/Button';
import { Screen } from '@/ui/Screen';
import { EmptyState, ErrorState, Loading } from '@/ui/States';
import { StatusPill } from '@/ui/StatusPill';
import { Text } from '@/ui/Text';

/** A scanned part label: the part and its stock in each store at my sites. Read-only. */
export function PartScreen() {
  const { id } = useLocalSearchParams<{ id: string }>();
  const router = useRouter();
  const { colors } = useTheme();
  const { inventory } = useAuth();
  const [load, reload] = useLoad(
    async () => {
      if (!inventory) return null;
      const part = await inventory.getPart(id);
      return part ? { part, stock: await inventory.stock(part.id) } : null;
    },
    [id, inventory],
  );

  const header = (
    <View style={[styles.top, { borderBottomColor: colors.line }]}>
      <Pressable
        accessibilityRole="button"
        accessibilityLabel="Back"
        onPress={() => (router.canGoBack() ? router.back() : router.replace('/'))}
        style={styles.iconButton}
      >
        <MaterialCommunityIcons name="chevron-left" size={28} color={colors.text} />
      </Pressable>
      <Text variant="mono" color="action">
        {load.data?.part.number ?? 'Part'}
      </Text>
    </View>
  );

  if (load.status === 'error' && !load.data) {
    return (
      <Screen>
        {header}
        <ErrorState title="Could not open this part" message={load.error.message} onRetry={reload} />
      </Screen>
    );
  }
  if (!load.data) {
    return (
      <Screen>
        {header}
        {load.status === 'loading' ? (
          <Loading label="Opening the part…" />
        ) : (
          <EmptyState title="Part not found" message="This part is not in your company’s catalogue. Check the number on the label." />
        )}
      </Screen>
    );
  }

  const { part, stock } = load.data;
  return (
    <Screen>
      {header}
      <ScrollView contentContainerStyle={styles.scroll}>
        <Text variant="heading" accessibilityRole="header">
          {part.name}
        </Text>
        <Text color="muted">
          {part.number} · {part.category || 'No category'} · unit: {part.unit}
        </Text>
        {!part.active ? <StatusPill kind="none" label="Archived" /> : null}
        {part.description ? <Text>{part.description}</Text> : null}
        <Text variant="label" color="muted">
          STOCK
        </Text>
        {stock.length === 0 ? (
          <Text color="muted">None of the stores at your sites keeps this part.</Text>
        ) : (
          stock.map((s) => (
            <View key={s.store.id} style={[styles.card, { borderColor: colors.line, backgroundColor: colors.surface }]}>
              <View style={styles.row}>
                <Text variant="strong" style={styles.grow}>
                  {s.store.name}
                </Text>
                {s.low ? <StatusPill kind="warn" label="Low" /> : null}
              </View>
              <Text variant="mono" color={s.available > 0 ? 'ok' : 'muted'}>
                {formatQuantity(s.available, part.unit)} free
              </Text>
              <Text variant="small" color="muted">
                {formatQuantity(s.onHand, part.unit)} on hand · {formatQuantity(s.reserved, part.unit)} kept for jobs
                {s.bin ? ` · bin ${s.bin}` : ''}
              </Text>
            </View>
          ))
        )}
        <Button variant="ghost" label="Scan another" onPress={() => router.navigate('/scan')} />
      </ScrollView>
    </Screen>
  );
}

const styles = StyleSheet.create({
  top: { flexDirection: 'row', alignItems: 'center', gap: 4, paddingHorizontal: 8, paddingVertical: 4, borderBottomWidth: 1 },
  iconButton: { width: touchTarget, height: touchTarget, alignItems: 'center', justifyContent: 'center' },
  scroll: { padding: 16, gap: 12 },
  card: { padding: 12, borderRadius: radiusLg, borderWidth: 1, gap: 4 },
  row: { flexDirection: 'row', alignItems: 'center', gap: 8 },
  grow: { flex: 1 },
});
