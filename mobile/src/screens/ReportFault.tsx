import { useRouter } from 'expo-router';
import { useState } from 'react';
import { Pressable, StyleSheet, TextInput, View } from 'react-native';
import type { Asset } from '@/api/assets';
import { isTryAgainSoon } from '@/api/http';
import type { Priority, WorkOrder, WorkOrdersApi } from '@/api/workorders';
import { priorityLabel } from '@/jobs/workorder';
import { useTheme } from '@/theme/ThemeProvider';
import { fonts, radiusLg, touchTarget } from '@/theme/tokens';
import { Button } from '@/ui/Button';
import { Text } from '@/ui/Text';

const priorities: Priority[] = ['low', 'normal', 'high', 'urgent'];

type Sent = { status: 'idle' } | { status: 'sending' } | { status: 'error'; message: string; retry: boolean } | { status: 'sent'; workOrder: WorkOrder };

/** Raises a request on the asset (POST /api/workorders/workorders). Needs signal: a planner should see it straight away. */
export function ReportFault({ asset, workorders }: { asset: Asset; workorders: WorkOrdersApi }) {
  const { colors } = useTheme();
  const router = useRouter();
  const [open, setOpen] = useState(false);
  const [title, setTitle] = useState('');
  const [description, setDescription] = useState('');
  const [priority, setPriority] = useState<Priority>('normal');
  const [sent, setSent] = useState<Sent>({ status: 'idle' });

  const submit = () => {
    setSent({ status: 'sending' });
    workorders.raise({ assetId: asset.id, title: title.trim(), description: description.trim(), priority }).then(
      (workOrder) => setSent({ status: 'sent', workOrder }),
      (error: unknown) =>
        setSent({ status: 'error', message: error instanceof Error ? error.message : String(error), retry: isTryAgainSoon(error) }),
    );
  };

  if (sent.status === 'sent') {
    return (
      <View style={[styles.box, { borderColor: colors.line, backgroundColor: colors.okBg }]} accessibilityRole="alert">
        <Text variant="strong" style={{ color: colors.ok }}>
          Reported as {sent.workOrder.number}
        </Text>
        <Text style={{ color: colors.ok }}>A planner will review it and assign someone.</Text>
        <Button variant="ghost" label={`Open ${sent.workOrder.number}`} onPress={() => router.push(`/job/${sent.workOrder.id}`)} />
      </View>
    );
  }

  if (!open) return <Button variant="ghost" label="Report a fault" onPress={() => setOpen(true)} />;

  return (
    <View style={[styles.box, { borderColor: colors.line, backgroundColor: colors.surface }]}>
      <Text variant="strong">Report a fault on {asset.tag}</Text>
      <Text variant="small" color="muted">
        What is wrong?
      </Text>
      <TextInput
        accessibilityLabel="What is wrong"
        value={title}
        onChangeText={setTitle}
        placeholder="Fan rattles at full speed"
        placeholderTextColor={colors.muted}
        style={[styles.input, { borderColor: colors.line, backgroundColor: colors.sunken, color: colors.text }]}
      />
      <Text variant="small" color="muted">
        Details (optional)
      </Text>
      <TextInput
        accessibilityLabel="Details"
        value={description}
        onChangeText={setDescription}
        multiline
        placeholder="When it started, what you saw or heard"
        placeholderTextColor={colors.muted}
        style={[styles.input, styles.multiline, { borderColor: colors.line, backgroundColor: colors.sunken, color: colors.text }]}
      />
      <Text variant="small" color="muted">
        How urgent?
      </Text>
      <View accessibilityRole="radiogroup" accessibilityLabel="Priority" style={[styles.group, { borderColor: colors.line }]}>
        {priorities.map((p) => {
          const on = p === priority;
          return (
            <Pressable
              key={p}
              accessibilityRole="radio"
              accessibilityState={{ checked: on }}
              accessibilityLabel={priorityLabel[p].label}
              onPress={() => setPriority(p)}
              style={[styles.option, on && { backgroundColor: colors.action }]}
            >
              <Text variant="strong" style={{ color: on ? colors.onAction : colors.text, fontSize: 14 }}>
                {priorityLabel[p].label}
              </Text>
            </Pressable>
          );
        })}
      </View>
      {sent.status === 'error' ? (
        <View accessibilityRole="alert" style={styles.gap}>
          <Text style={{ color: colors.fault }}>{sent.message}</Text>
          {sent.retry ? <Button variant="ghost" label="Try again" onPress={submit} /> : null}
        </View>
      ) : null}
      <Button
        label="Send report"
        busy={sent.status === 'sending'}
        disabledReason={title.trim() ? null : 'Say what is wrong in a few words first.'}
        onPress={submit}
      />
      <Button variant="ghost" label="Cancel" onPress={() => setOpen(false)} />
    </View>
  );
}

const styles = StyleSheet.create({
  box: { padding: 14, borderRadius: radiusLg, borderWidth: 1, gap: 8 },
  gap: { gap: 8 },
  input: { minHeight: touchTarget, borderWidth: 2, borderRadius: radiusLg, paddingHorizontal: 12, fontSize: 16, fontFamily: fonts.sans },
  multiline: { minHeight: 88, paddingTop: 10, textAlignVertical: 'top' },
  group: { flexDirection: 'row', borderWidth: 2, borderRadius: radiusLg, padding: 2, gap: 2 },
  option: { flex: 1, minHeight: touchTarget, alignItems: 'center', justifyContent: 'center', borderRadius: 6 },
});
