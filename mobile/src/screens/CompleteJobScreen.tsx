import MaterialCommunityIcons from '@expo/vector-icons/MaterialCommunityIcons';
import { useLocalSearchParams, useRouter } from 'expo-router';
import { useState } from 'react';
import { Pressable, ScrollView, StyleSheet, TextInput, View } from 'react-native';
import { formatMinutes } from '@/jobs/workorder';
import { useWorkOrder } from '@/jobs/useWorkOrder';
import { useOffline } from '@/offline/OfflineProvider';
import { useTheme } from '@/theme/ThemeProvider';
import { fonts, radiusLg, touchTarget } from '@/theme/tokens';
import { Button } from '@/ui/Button';
import { Screen } from '@/ui/Screen';
import { EmptyState, ErrorState, Loading } from '@/ui/States';
import { Text } from '@/ui/Text';

export function CompleteJobScreen() {
  const { id } = useLocalSearchParams<{ id: string }>();
  const router = useRouter();
  const { colors } = useTheme();
  const { load, reload, job, actions, change } = useWorkOrder(id);
  const { state } = useOffline();
  const [note, setNote] = useState('');
  const [finished, setFinished] = useState(false);
  const [saving, setSaving] = useState(false);
  const [saveError, setSaveError] = useState<string | null>(null);

  if (finished) {
    const waiting = state.pending.some((p) => p.change.kind === 'wo.complete' && p.change.workOrderId === id);
    return (
      <Screen>
        <View style={styles.done}>
          <View style={[styles.tick, { backgroundColor: colors.okBg }]}>
            <MaterialCommunityIcons name="check-bold" size={36} color={colors.ok} />
          </View>
          <Text variant="title" accessibilityRole="header">
            Job completed
          </Text>
          <Text color="muted" style={styles.centered}>
            {waiting
              ? 'Saved on this phone. It will be sent to the office automatically when you are back online.'
              : 'Sent to the office. The planner can see it now.'}
          </Text>
          <Button label="Back to my jobs" onPress={() => router.dismissTo('/')} style={styles.wide} />
        </View>
      </Screen>
    );
  }

  const header = (
    <View style={[styles.top, { borderBottomColor: colors.line }]}>
      <Pressable accessibilityRole="button" accessibilityLabel="Back to the job" onPress={() => router.back()} style={styles.iconButton}>
        <MaterialCommunityIcons name="chevron-left" size={28} color={colors.text} />
      </Pressable>
      <Text variant="strong">Complete {job?.number ?? 'job'}</Text>
    </View>
  );

  if (load.status === 'error' && !job) {
    return (
      <Screen>
        {header}
        <ErrorState title="Could not open this job" message={load.error.message} onRetry={reload} />
      </Screen>
    );
  }
  if (!job) {
    return (
      <Screen>
        {header}
        {load.status === 'loading' ? (
          <Loading label="Opening the job…" />
        ) : (
          <EmptyState title="Job not found" message="This job is no longer assigned to you. Go back to My jobs." />
        )}
      </Screen>
    );
  }

  const reason = actions.find((a) => a.action === 'complete')?.cannotReason ?? (actions.length ? null : 'This job can’t be completed.');
  const readings = job.checklist.filter((s) => s.unit && s.reading !== null);

  return (
    <Screen>
      {header}
      <ScrollView contentContainerStyle={styles.scroll} keyboardShouldPersistTaps="handled">
        <Text variant="heading">{job.title}</Text>
        <Text color="muted">
          {job.asset.tag} · {job.asset.name}
        </Text>
        <View style={[styles.card, { borderColor: colors.line, backgroundColor: colors.surface }]}>
          <Text variant="label" color="muted">
            SUMMARY
          </Text>
          <Text>
            Checklist: {job.checklist.filter((s) => s.done).length} of {job.checklist.length} steps done
          </Text>
          {readings.map((s) => (
            <Text key={s.id}>
              {s.text}: {s.reading} {s.unit}
            </Text>
          ))}
          <Text>Labour: {formatMinutes(job.labourMinutes)}</Text>
        </View>
        <Text variant="strong">Note for the planner (optional)</Text>
        <TextInput
          accessibilityLabel="Completion note"
          value={note}
          onChangeText={setNote}
          multiline
          placeholder="What was done, anything to follow up"
          placeholderTextColor={colors.muted}
          style={[styles.input, { borderColor: colors.line, backgroundColor: colors.sunken, color: colors.text }]}
        />
      </ScrollView>
      <View style={[styles.footer, { borderTopColor: colors.line, backgroundColor: colors.surface }]}>
        {saveError ? (
          <Text variant="small" accessibilityRole="alert" style={{ color: colors.fault }}>
            {saveError}
          </Text>
        ) : null}
        <Button
          label="Complete job"
          disabledReason={reason}
          busy={saving}
          onPress={() => {
            setSaving(true);
            setSaveError(null);
            change({ kind: 'wo.complete', workOrderId: job.id, number: job.number, note: note.trim() || null }).then(
              () => setFinished(true),
              (error: unknown) => {
                setSaving(false);
                setSaveError(`Could not save this on the phone: ${error instanceof Error ? error.message : String(error)}. Free some storage space and try again.`);
              },
            );
          }}
        />
      </View>
    </Screen>
  );
}

const styles = StyleSheet.create({
  top: { flexDirection: 'row', alignItems: 'center', gap: 4, paddingHorizontal: 8, paddingVertical: 4, borderBottomWidth: 1 },
  iconButton: { width: touchTarget, height: touchTarget, alignItems: 'center', justifyContent: 'center' },
  scroll: { padding: 16, gap: 12 },
  card: { padding: 14, borderRadius: 10, borderWidth: 1, gap: 6 },
  input: { minHeight: 96, borderWidth: 2, borderRadius: radiusLg, padding: 12, fontSize: 16, fontFamily: fonts.sans, textAlignVertical: 'top' },
  footer: { paddingHorizontal: 16, paddingTop: 12, paddingBottom: 16, borderTopWidth: 1, gap: 8 },
  done: { flex: 1, alignItems: 'center', justifyContent: 'center', gap: 14, padding: 24 },
  tick: { width: 72, height: 72, borderRadius: 36, alignItems: 'center', justifyContent: 'center' },
  centered: { textAlign: 'center', maxWidth: 320 },
  wide: { alignSelf: 'stretch' },
});
