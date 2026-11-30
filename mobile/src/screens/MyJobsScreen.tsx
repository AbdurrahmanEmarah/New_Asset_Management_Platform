import MaterialCommunityIcons from '@expo/vector-icons/MaterialCommunityIcons';
import { useFocusEffect, useRouter } from 'expo-router';
import { useCallback, useRef, useState } from 'react';
import { FlatList, Pressable, StyleSheet, View } from 'react-native';
import { demoNetwork, type Change } from '@/api';
import { isOpen, type MyJobsFilter, type WorkOrderStatus, type WorkOrderSummary } from '@/api/workorders';
import { useAuth } from '@/auth/AuthProvider';
import { useLoad } from '@/hooks';
import { loadMyJobs } from '@/jobs/repository';
import { dueLabel, priorityLabel, statusLabel } from '@/jobs/workorder';
import { useOffline } from '@/offline/OfflineProvider';
import { useTheme } from '@/theme/ThemeProvider';
import { radiusLg, touchTarget } from '@/theme/tokens';
import { Button } from '@/ui/Button';
import { Screen } from '@/ui/Screen';
import { EmptyState, ErrorState, Loading } from '@/ui/States';
import { StatusPill } from '@/ui/StatusPill';
import { Text } from '@/ui/Text';

const dateFormat = new Intl.DateTimeFormat('en-GB', { weekday: 'short', day: 'numeric', month: 'short' });
const timeFormat = new Intl.DateTimeFormat('en-GB', { hour: '2-digit', minute: '2-digit' });

const filters: { value: MyJobsFilter; label: string }[] = [
  { value: 'open', label: 'Open' },
  { value: 'overdue', label: 'Overdue' },
];

/** The status after the status changes still waiting on the phone. */
function statusAfter(job: WorkOrderSummary, pending: Change[]): WorkOrderStatus {
  let status = job.status;
  for (const c of pending) {
    if (c.kind === 'asset.photo' || c.workOrderId !== job.id) continue;
    if (c.kind === 'wo.start' || c.kind === 'wo.resume') status = 'in_progress';
    else if (c.kind === 'wo.hold') status = 'on_hold';
    else if (c.kind === 'wo.complete') status = 'completed';
  }
  return status;
}

export function MyJobsScreen() {
  const router = useRouter();
  const { colors } = useTheme();
  const { session, workorders } = useAuth();
  const { state, sendNow } = useOffline();
  const [filter, setFilter] = useState<MyJobsFilter>('open');
  const [load, reload] = useLoad(
    () => (workorders ? loadMyJobs(workorders, filter) : Promise.resolve({ jobs: [], savedAt: null })),
    [workorders, filter],
  );
  const [online, setOnline] = useState(demoNetwork.isOnline());
  const demo = session.status === 'signed-in' && session.demo;

  // Refresh when coming back to the list (e.g. after completing a job).
  const firstFocus = useRef(true);
  useFocusEffect(
    useCallback(() => {
      if (firstFocus.current) firstFocus.current = false;
      else reload();
    }, [reload]),
  );

  const toggleNetwork = () => {
    const next = !online;
    demoNetwork.setOnline(next);
    setOnline(next);
    if (next) {
      sendNow();
      reload();
    }
  };

  const pending = state.pending.map((p) => p.change);
  const jobs = load.data?.jobs.map((j) => ({ ...j, status: statusAfter(j, pending) })).filter((j) => isOpen(j.status));

  return (
    <Screen>
      <View style={styles.header}>
        <View style={styles.grow}>
          <Text variant="label" color="muted">
            {dateFormat.format(new Date()).toUpperCase()}
          </Text>
          <Text variant="title" accessibilityRole="header">
            My jobs
          </Text>
        </View>
        {demo ? (
          <Pressable
            accessibilityRole="switch"
            accessibilityState={{ checked: !online }}
            accessibilityLabel={online ? 'Pretend there is no signal (demo)' : 'Go back online (demo)'}
            onPress={toggleNetwork}
            style={styles.iconButton}
          >
            <MaterialCommunityIcons name={online ? 'wifi' : 'wifi-off'} size={24} color={online ? colors.text : colors.warn} />
          </Pressable>
        ) : null}
      </View>
      <View style={styles.scan}>
        <Button
          label="Scan an asset"
          onPress={() => router.navigate('/scan')}
          icon={<MaterialCommunityIcons name="qrcode-scan" size={22} color={colors.onAction} />}
        />
      </View>

      <View accessibilityRole="tablist" style={[styles.filters, { borderColor: colors.line }]}>
        {filters.map((f) => {
          const on = f.value === filter;
          return (
            <Pressable
              key={f.value}
              accessibilityRole="tab"
              accessibilityState={{ selected: on }}
              accessibilityLabel={`${f.label} jobs`}
              onPress={() => setFilter(f.value)}
              style={[styles.filter, on && { backgroundColor: colors.action }]}
            >
              <Text variant="strong" style={{ color: on ? colors.onAction : colors.text }}>
                {f.label}
              </Text>
            </Pressable>
          );
        })}
      </View>

      {load.data?.savedAt ? (
        <Text variant="small" color="muted" style={styles.note}>
          No connection. Showing the jobs saved on this phone at {timeFormat.format(new Date(load.data.savedAt))}.
        </Text>
      ) : null}

      {load.status === 'error' && !load.data ? (
        <ErrorState title="Could not load your jobs" message={load.error.message} onRetry={reload} />
      ) : !jobs ? (
        <Loading label="Loading your jobs…" />
      ) : jobs.length === 0 ? (
        <EmptyState
          title={filter === 'overdue' ? 'Nothing overdue' : 'No jobs for you right now'}
          message={
            filter === 'overdue'
              ? 'None of your jobs is past its due date. Switch to Open to see the rest.'
              : 'New jobs show up here when a planner assigns them to you. Check again later.'
          }
        />
      ) : (
        <FlatList
          data={jobs}
          keyExtractor={(j) => j.id}
          contentContainerStyle={styles.list}
          refreshing={load.status === 'loading'}
          onRefresh={reload}
          renderItem={({ item }) => <JobCard job={item} onPress={() => router.push(`/job/${item.id}`)} />}
        />
      )}
    </Screen>
  );
}

function JobCard({ job, onPress }: { job: WorkOrderSummary; onPress: () => void }) {
  const { colors } = useTheme();
  const st = statusLabel[job.status];
  const pr = priorityLabel[job.priority];
  const due = dueLabel(job.dueOn, job.overdue);
  return (
    <Pressable
      accessibilityRole="button"
      accessibilityLabel={`${job.number}: ${job.title}. ${st.label}. ${pr.label} priority. Due ${due}.`}
      onPress={onPress}
      style={({ pressed }) => [styles.card, { backgroundColor: colors.surface, borderColor: colors.line }, pressed && { opacity: 0.85 }]}
    >
      <View style={styles.row}>
        <Text variant="mono" color="action">
          {job.number}
        </Text>
        <View style={styles.grow} />
        <StatusPill kind={st.kind} label={st.label} />
      </View>
      <Text variant="strong">{job.title}</Text>
      <Text variant="small" color="muted">
        {job.asset.tag} · {job.asset.name}
      </Text>
      <View style={styles.row}>
        <StatusPill kind={pr.kind} label={pr.label} />
        <View style={styles.grow} />
        <Text variant="mono" color={job.overdue ? 'fault' : 'muted'}>
          {due}
        </Text>
      </View>
    </Pressable>
  );
}

const styles = StyleSheet.create({
  header: { flexDirection: 'row', alignItems: 'center', gap: 8, paddingHorizontal: 16, paddingTop: 16, paddingBottom: 8 },
  grow: { flex: 1 },
  iconButton: { width: touchTarget, height: touchTarget, alignItems: 'center', justifyContent: 'center', borderRadius: 8 },
  scan: { paddingHorizontal: 16, paddingBottom: 12 },
  filters: { flexDirection: 'row', marginHorizontal: 16, marginBottom: 12, borderWidth: 2, borderRadius: radiusLg, padding: 2, gap: 2 },
  filter: { flex: 1, minHeight: touchTarget, alignItems: 'center', justifyContent: 'center', borderRadius: 6 },
  note: { paddingHorizontal: 16, paddingBottom: 8 },
  list: { paddingHorizontal: 16, paddingBottom: 16, gap: 10 },
  card: { padding: 14, borderRadius: 10, borderWidth: 1, gap: 8 },
  row: { flexDirection: 'row', alignItems: 'center', gap: 8 },
});
