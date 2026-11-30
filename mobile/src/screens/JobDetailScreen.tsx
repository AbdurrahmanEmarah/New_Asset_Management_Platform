import MaterialCommunityIcons from '@expo/vector-icons/MaterialCommunityIcons';
import { useLocalSearchParams, useRouter } from 'expo-router';
import { useState } from 'react';
import { Pressable, ScrollView, StyleSheet, TextInput, View } from 'react-native';
import type { ActionOption, ChecklistItem, WorkOrder, WorkOrderChange } from '@/api/workorders';
import { takePhoto } from '@/assets/photos';
import { dueLabel, formatMinutes, parseReading, priorityLabel, statusLabel } from '@/jobs/workorder';
import { useWorkOrder } from '@/jobs/useWorkOrder';
import { useOffline } from '@/offline/OfflineProvider';
import type { Conflict } from '@/offline/queue';
import { useTheme } from '@/theme/ThemeProvider';
import { fonts, radiusLg, touchTarget } from '@/theme/tokens';
import { Button } from '@/ui/Button';
import { Screen } from '@/ui/Screen';
import { EmptyState, ErrorState, Loading } from '@/ui/States';
import { StatusPill } from '@/ui/StatusPill';
import { Text } from '@/ui/Text';
import { JobParts } from './JobParts';

type Change = (c: WorkOrderChange) => Promise<void>;

export function JobDetailScreen() {
  const { id } = useLocalSearchParams<{ id: string }>();
  const router = useRouter();
  const { colors } = useTheme();
  const { load, reload, job, actions, waiting, conflicts, change } = useWorkOrder(id);

  const header = (
    <View style={[styles.top, { borderBottomColor: colors.line }]}>
      <Pressable
        accessibilityRole="button"
        accessibilityLabel="Back to my jobs"
        onPress={() => (router.canGoBack() ? router.back() : router.replace('/'))}
        style={styles.iconButton}
      >
        <MaterialCommunityIcons name="chevron-left" size={28} color={colors.text} />
      </Pressable>
      <Text variant="mono" color="action">
        {job?.number ?? 'Job'}
      </Text>
      <View style={styles.grow} />
      {job ? <StatusPill kind={statusLabel[job.status].kind} label={statusLabel[job.status].label} /> : null}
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
          <EmptyState title="Job not found" message="This job is no longer assigned to you, or it was removed. Go back to My jobs." />
        )}
      </Screen>
    );
  }

  const find = (name: string) => actions.find((a) => a.action === name);
  const complete = find('complete');
  const canTick = job.status === 'in_progress' ? null : 'Start the job to tick its steps.';
  const editable = job.status !== 'completed' && job.status !== 'closed' && job.status !== 'cancelled';

  return (
    <Screen>
      {header}
      <ScrollView contentContainerStyle={styles.scroll} keyboardShouldPersistTaps="handled">
        {conflicts.length > 0 ? <Review conflicts={conflicts} onReload={reload} /> : null}

        <View style={styles.pad}>
          <Text variant="heading" accessibilityRole="header">
            {job.title}
          </Text>
          <Pressable
            accessibilityRole="link"
            accessibilityLabel={`Open asset ${job.asset.tag}: ${job.asset.name}`}
            onPress={() => router.push(`/asset/${job.asset.id}`)}
            style={styles.assetLink}
          >
            <MaterialCommunityIcons name="cube-outline" size={20} color={colors.action} />
            <Text color="action">
              {job.asset.tag} · {job.asset.name}
            </Text>
          </Pressable>
          <View style={styles.row}>
            <StatusPill kind={priorityLabel[job.priority].kind} label={`${priorityLabel[job.priority].label} priority`} />
            <View style={styles.grow} />
            <Text variant="mono" color={job.overdue ? 'fault' : 'muted'}>
              {dueLabel(job.dueOn, job.overdue)}
            </Text>
          </View>
          {job.description ? <Text color="muted">{job.description}</Text> : null}
          {job.status === 'on_hold' && job.holdReason ? (
            <Text variant="small" style={{ color: colors.warn }}>
              On hold: {job.holdReason}
            </Text>
          ) : null}
          {waiting ? (
            <Text variant="small" color="muted">
              Some changes are saved on this phone and not sent yet.
            </Text>
          ) : null}
        </View>

        <Moves job={job} find={find} change={change} />

        {job.checklist.length > 0 ? (
          <View style={[styles.section, { backgroundColor: colors.surface, borderColor: colors.line }]}>
            <View style={styles.sectionHead}>
              <Text variant="label" color="muted">
                CHECKLIST
              </Text>
              <View style={styles.grow} />
              <Text variant="mono" color="muted">
                {job.checklist.filter((s) => s.done).length} / {job.checklist.length}
              </Text>
            </View>
            {job.checklist.map((s) => (
              <Step
                key={s.id}
                job={job}
                step={s}
                blocked={canTick}
                error={conflicts.find((c) => c.change.kind === 'wo.tick' && c.change.itemId === s.id && !c.heldBack)?.message ?? null}
                change={change}
              />
            ))}
          </View>
        ) : null}

        <JobParts job={job} />

        {editable ? <Notes job={job} change={change} /> : null}
        {editable ? <Labour job={job} change={change} /> : null}
        <Photo job={job} />
      </ScrollView>

      {complete ? (
        <View style={[styles.footer, { borderTopColor: colors.line, backgroundColor: colors.surface }]}>
          <Button label="Complete job" disabledReason={complete.cannotReason} onPress={() => router.push(`/job/${job.id}/complete`)} />
        </View>
      ) : null}
    </Screen>
  );
}

/** Start, hold (with a reason) and resume. Complete has its own screen. */
function Moves({ job, find, change }: { job: WorkOrder; find: (name: string) => ActionOption | undefined; change: Change }) {
  const [holding, setHolding] = useState(false);
  const [reason, setReason] = useState('');
  const { colors } = useTheme();
  const start = find('start');
  const hold = find('hold');
  const resume = find('resume');
  const base = { workOrderId: job.id, number: job.number };
  const showStart = start && (!start.cannotReason || job.status === 'approved' || job.status === 'assigned');
  const showResume = resume && (!resume.cannotReason || job.status === 'on_hold');
  const showHold = hold && !hold.cannotReason;
  if (!showStart && !showResume && !showHold) return null;

  return (
    <View style={[styles.pad, styles.gap]}>
      {showStart ? <Button label="Start job" disabledReason={start.cannotReason} onPress={() => void change({ kind: 'wo.start', ...base })} /> : null}
      {showResume ? <Button label="Resume job" disabledReason={resume.cannotReason} onPress={() => void change({ kind: 'wo.resume', ...base })} /> : null}
      {showHold && !holding ? <Button variant="ghost" label="Put on hold" onPress={() => setHolding(true)} /> : null}
      {showHold && holding ? (
        <View style={styles.gap}>
          <Text variant="strong">Why is the job on hold?</Text>
          <TextInput
            accessibilityLabel="Hold reason"
            value={reason}
            onChangeText={setReason}
            placeholder="Waiting for a part"
            placeholderTextColor={colors.muted}
            style={[styles.input, { borderColor: colors.line, backgroundColor: colors.sunken, color: colors.text }]}
          />
          <Button
            label="Put on hold"
            disabledReason={reason.trim() ? null : 'Say why the job is on hold, so the planner knows what it is waiting for.'}
            onPress={() => {
              void change({ kind: 'wo.hold', ...base, reason: reason.trim() });
              setHolding(false);
              setReason('');
            }}
          />
          <Button variant="ghost" label="Cancel" onPress={() => setHolding(false)} />
        </View>
      ) : null}
    </View>
  );
}

function Step({ job, step, blocked, error, change }: { job: WorkOrder; step: ChecklistItem; blocked: string | null; error: string | null; change: Change }) {
  const { colors } = useTheme();
  const [draft, setDraft] = useState<string | null>(null);
  const typed = draft ?? (step.reading !== null ? String(step.reading) : '');
  const reading = step.unit ? parseReading(typed) : null;
  const readingProblem =
    step.unit && !step.done
      ? typed.trim() === ''
        ? `Enter the reading in ${step.unit} first.`
        : reading === null
          ? 'Use a number, like 6.5.'
          : null
      : null;
  const reason = blocked ?? readingProblem;

  return (
    <View style={[styles.step, { borderTopColor: colors.lineSoft }]}>
      <View style={styles.stepRow}>
        <Pressable
          accessibilityRole="checkbox"
          accessibilityState={{ checked: step.done, disabled: Boolean(reason) }}
          accessibilityLabel={step.text}
          accessibilityHint={reason ?? undefined}
          disabled={Boolean(reason)}
          onPress={() =>
            void change({
              kind: 'wo.tick',
              workOrderId: job.id,
              number: job.number,
              itemId: step.id,
              done: !step.done,
              reading: !step.done ? reading : null,
            }).then(() => setDraft(null))
          }
          style={[styles.stepPress, reason && { opacity: 0.6 }]}
        >
          <View
            style={[
              styles.box,
              { borderColor: step.done ? colors.action : colors.line, backgroundColor: step.done ? colors.action : colors.sunken },
            ]}
          >
            {step.done ? <MaterialCommunityIcons name="check-bold" size={16} color={colors.onAction} /> : null}
          </View>
          <Text style={styles.grow}>{step.text}</Text>
        </Pressable>
        {step.unit ? (
          <TextInput
            accessibilityLabel={`${step.text} reading (${step.unit})`}
            value={typed}
            editable={!step.done && !blocked}
            onChangeText={setDraft}
            inputMode="decimal"
            keyboardType="decimal-pad"
            placeholder={step.unit}
            placeholderTextColor={colors.muted}
            style={[styles.reading, { borderColor: error ? colors.fault : colors.line, backgroundColor: colors.sunken, color: colors.text }]}
          />
        ) : null}
      </View>
      {error ? (
        <Text variant="small" accessibilityRole="alert" style={{ color: colors.fault, fontFamily: fonts.sansBold }}>
          {error}
        </Text>
      ) : reason && !blocked ? (
        <Text variant="small" color="muted">
          {reason}
        </Text>
      ) : step.done && step.doneByName ? (
        <Text variant="small" color="muted">
          Done by {step.doneByName}
          {step.reading !== null ? ` · ${step.reading} ${step.unit ?? ''}` : ''}
        </Text>
      ) : null}
    </View>
  );
}

function Notes({ job, change }: { job: WorkOrder; change: Change }) {
  const { colors } = useTheme();
  const [text, setText] = useState('');
  return (
    <View style={[styles.pad, styles.gap]}>
      <Text variant="label" color="muted">
        NOTES
      </Text>
      {job.notes.length === 0 ? <Text color="muted">No notes yet.</Text> : null}
      {job.notes.map((n) => (
        <View key={n.id} style={[styles.card, { borderColor: colors.line, backgroundColor: colors.surface }]}>
          <Text>{n.text}</Text>
          <Text variant="small" color="muted">
            {n.authorName}
          </Text>
        </View>
      ))}
      <TextInput
        accessibilityLabel="New note"
        value={text}
        onChangeText={setText}
        multiline
        placeholder="What did you find or do?"
        placeholderTextColor={colors.muted}
        style={[styles.input, styles.multiline, { borderColor: colors.line, backgroundColor: colors.sunken, color: colors.text }]}
      />
      <Button
        variant="ghost"
        label="Add note"
        disabledReason={text.trim() ? null : 'Type a note first.'}
        onPress={() => {
          void change({ kind: 'wo.note', workOrderId: job.id, number: job.number, text: text.trim() });
          setText('');
        }}
      />
    </View>
  );
}

export function minutesProblem(value: string): string | null {
  const t = value.trim();
  if (t === '') return 'Enter the minutes you worked, like 30.';
  if (!/^\d+$/.test(t)) return 'Enter minutes as a whole number, like 30.';
  const n = Number(t);
  if (n < 1 || n > 1440) return 'Use 1 to 1440 minutes (one day).';
  return null;
}

function Labour({ job, change }: { job: WorkOrder; change: Change }) {
  const { colors } = useTheme();
  const [minutes, setMinutes] = useState('');
  const problem = minutesProblem(minutes);
  return (
    <View style={[styles.pad, styles.gap]}>
      <View style={styles.row}>
        <Text variant="label" color="muted">
          LABOUR
        </Text>
        <View style={styles.grow} />
        <Text variant="mono" color="muted">
          {formatMinutes(job.labourMinutes)}
        </Text>
      </View>
      {job.labour.map((l) => (
        <Text key={l.id} variant="small" color="muted">
          {formatMinutes(l.minutes)} · {l.byName}
          {l.note ? ` · ${l.note}` : ''}
        </Text>
      ))}
      <TextInput
        accessibilityLabel="Minutes worked"
        value={minutes}
        onChangeText={setMinutes}
        inputMode="numeric"
        keyboardType="number-pad"
        placeholder="Minutes, like 30"
        placeholderTextColor={colors.muted}
        style={[styles.input, { borderColor: colors.line, backgroundColor: colors.sunken, color: colors.text, fontFamily: fonts.mono }]}
      />
      <Button
        variant="ghost"
        label="Log time"
        disabledReason={problem}
        onPress={() => {
          void change({ kind: 'wo.labour', workOrderId: job.id, number: job.number, minutes: Number(minutes.trim()), note: null });
          setMinutes('');
        }}
      />
    </View>
  );
}

function Photo({ job }: { job: WorkOrder }) {
  const { colors } = useTheme();
  const { state, saveChange } = useOffline();
  const [taking, setTaking] = useState(false);
  const [problem, setProblem] = useState<string | null>(null);
  const waiting = state.pending.filter((p) => p.change.kind === 'asset.photo' && p.change.workOrderId === job.id).length;

  const add = () => {
    setTaking(true);
    setProblem(null);
    takePhoto(job.asset.tag)
      .then(async (r) => {
        if (r.status === 'problem') setProblem(r.message);
        if (r.status !== 'taken') return;
        await saveChange({
          kind: 'asset.photo',
          assetId: job.asset.id,
          assetTag: job.asset.tag,
          workOrderId: job.id,
          uri: r.file.uri,
          fileName: r.file.name,
          contentType: r.file.type,
          sizeBytes: r.file.sizeBytes,
        });
      })
      .catch((e: unknown) => setProblem(`Could not take the photo: ${e instanceof Error ? e.message : String(e)}`))
      .finally(() => setTaking(false));
  };

  return (
    <View style={[styles.pad, styles.gap]}>
      <Text variant="label" color="muted">
        PHOTOS
      </Text>
      <Text variant="small" color="muted">
        Photos are added to the asset’s documents ({job.asset.tag}).
        {waiting > 0 ? ` ${waiting === 1 ? '1 photo is' : `${waiting} photos are`} saved on this phone and will upload when there is signal.` : ''}
      </Text>
      {problem ? (
        <Text variant="small" accessibilityRole="alert" style={{ color: colors.fault }}>
          {problem}
        </Text>
      ) : null}
      <Button variant="ghost" label="Add a photo" busy={taking} onPress={add} />
    </View>
  );
}

/** Changes the server refused: the technician decides, instead of the phone retrying blindly. */
function Review({ conflicts, onReload }: { conflicts: Conflict[]; onReload: () => void }) {
  const { colors } = useTheme();
  const { retryConflict, dismissConflict } = useOffline();
  const refused = conflicts.filter((c) => !c.heldBack);
  const held = conflicts.filter((c) => c.heldBack);
  return (
    <View accessibilityRole="alert" style={[styles.review, { backgroundColor: colors.faultBg }]}>
      <Text variant="strong" style={{ color: colors.fault }}>
        Review this job
      </Text>
      {refused.map((c) => (
        <View key={c.id} style={styles.gap}>
          <Text style={{ color: colors.fault }}>{c.message}</Text>
          <View style={styles.row}>
            <Button
              variant="ghost"
              label="Send again"
              style={styles.grow}
              onPress={() => {
                retryConflict(c.id);
                onReload();
              }}
            />
            <Button variant="ghost" label="Discard" style={styles.grow} onPress={() => dismissConflict(c.id)} />
          </View>
        </View>
      ))}
      {held.length > 0 ? (
        <Text variant="small" style={{ color: colors.fault }}>
          {held.length === 1 ? '1 later change is' : `${held.length} later changes are`} waiting behind it. Send again sends
          {held.length === 1 ? ' it' : ' them'} too; Discard keeps {held.length === 1 ? 'it' : 'them'} here to decide one by one.
        </Text>
      ) : null}
      {held.length > 0 && refused.length === 0
        ? held.map((c) => (
            <View key={c.id} style={styles.row}>
              <Button variant="ghost" label="Send again" style={styles.grow} onPress={() => retryConflict(c.id)} />
              <Button variant="ghost" label="Discard" style={styles.grow} onPress={() => dismissConflict(c.id)} />
            </View>
          ))
        : null}
    </View>
  );
}

const styles = StyleSheet.create({
  top: { flexDirection: 'row', alignItems: 'center', gap: 4, paddingLeft: 8, paddingRight: 16, paddingVertical: 4, borderBottomWidth: 1 },
  iconButton: { width: touchTarget, height: touchTarget, alignItems: 'center', justifyContent: 'center' },
  grow: { flex: 1 },
  scroll: { paddingVertical: 14, gap: 18 },
  pad: { paddingHorizontal: 16, gap: 6 },
  gap: { gap: 10 },
  row: { flexDirection: 'row', alignItems: 'center', gap: 8 },
  assetLink: { flexDirection: 'row', alignItems: 'center', gap: 6, minHeight: touchTarget },
  section: { borderTopWidth: 1, borderBottomWidth: 1 },
  sectionHead: { flexDirection: 'row', alignItems: 'center', paddingHorizontal: 14, paddingTop: 12, paddingBottom: 6 },
  step: { paddingHorizontal: 14, paddingVertical: 4, borderTopWidth: 1, gap: 4 },
  stepRow: { flexDirection: 'row', alignItems: 'center', gap: 8 },
  stepPress: { flex: 1, flexDirection: 'row', alignItems: 'center', gap: 12, minHeight: 52 },
  box: { width: 26, height: 26, borderRadius: 6, borderWidth: 2, alignItems: 'center', justifyContent: 'center' },
  reading: { width: 96, minHeight: touchTarget, borderWidth: 2, borderRadius: radiusLg, paddingHorizontal: 10, fontSize: 16, fontFamily: fonts.mono },
  input: { minHeight: touchTarget, borderWidth: 2, borderRadius: radiusLg, paddingHorizontal: 12, fontSize: 16, fontFamily: fonts.sans },
  multiline: { minHeight: 88, paddingTop: 10, textAlignVertical: 'top' },
  card: { padding: 12, borderRadius: radiusLg, borderWidth: 1, gap: 4 },
  review: { marginHorizontal: 16, padding: 14, borderRadius: radiusLg, gap: 10 },
  footer: { paddingHorizontal: 16, paddingTop: 12, paddingBottom: 16, borderTopWidth: 1 },
});
