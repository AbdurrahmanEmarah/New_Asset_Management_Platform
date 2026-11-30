import { useState } from 'react';
import { Pressable, StyleSheet, TextInput, View } from 'react-native';
import { formatQuantity, parseQuantity, type InventoryApi, type Part, type PartChange, type StockLevel } from '@/api/inventory';
import type { StatusKind } from '@/api/types';
import type { WorkOrder } from '@/api/workorders';
import { useAuth } from '@/auth/AuthProvider';
import { useLoad } from '@/hooks';
import { applyPartChanges, lineChangeReason, type ShownLine } from '@/jobs/parts';
import { useOffline } from '@/offline/OfflineProvider';
import { useTheme } from '@/theme/ThemeProvider';
import { fonts, radiusLg, touchTarget } from '@/theme/tokens';
import { Button } from '@/ui/Button';
import { StatusPill } from '@/ui/StatusPill';
import { Text } from '@/ui/Text';

const stateLabel: Record<ShownLine['state'], { label: string; kind: StatusKind }> = {
  planned: { label: 'Planned', kind: 'info' },
  issued: { label: 'Issued', kind: 'ok' },
  released: { label: 'Released', kind: 'none' },
};

/** The parts on a work order (owned by Inventory). Every change goes through the offline queue. */
export function JobParts({ job }: { job: WorkOrder }) {
  const { inventory } = useAuth();
  const { state, saveChange } = useOffline();
  const { colors } = useTheme();
  const pendingParts = state.pending.filter((p) => p.change.kind.startsWith('part.') && (p.change as PartChange).workOrderId === job.id);
  // Reload when this job's part changes have been sent.
  const [load, reload] = useLoad(
    () => (inventory ? inventory.workOrderParts(job.id) : Promise.resolve(null)),
    [job.id, inventory, pendingParts.length],
  );
  const [planning, setPlanning] = useState(false);
  if (!inventory) return null;

  const lines = load.data ? applyPartChanges(job.id, load.data.lines, pendingParts.map((p) => p.change)) : null;
  const finished = job.status === 'completed' || job.status === 'closed' || job.status === 'cancelled';
  const cannotPlan = load.data?.cannotPlanReason ?? (finished ? 'Parts can’t be planned on a finished job.' : null);
  const save = (c: PartChange) => void saveChange(c);

  return (
    <View style={[styles.pad, styles.gap]}>
      <Text variant="label" color="muted">
        PARTS
      </Text>
      {load.status === 'error' && !load.data ? (
        <View accessibilityRole="alert" style={styles.gap}>
          <Text style={{ color: colors.fault }}>Could not load the parts: {load.error.message}</Text>
          <Button variant="ghost" label="Try again" onPress={reload} />
        </View>
      ) : !lines ? (
        <Text color="muted">Loading parts…</Text>
      ) : lines.length === 0 ? (
        <Text color="muted">No parts planned yet. Add the parts you will use, so they are kept for you in the store.</Text>
      ) : (
        lines.map((l) => <Line key={l.id} job={job} line={l} save={save} />)
      )}
      {planning ? (
        <PlanPart job={job} inventory={inventory} onDone={() => setPlanning(false)} save={save} />
      ) : lines ? (
        <Button variant="ghost" label="Add a part" disabledReason={cannotPlan} onPress={() => setPlanning(true)} />
      ) : null}
    </View>
  );
}

function Line({ job, line, save }: { job: WorkOrder; line: ShownLine; save: (c: PartChange) => void }) {
  const { colors } = useTheme();
  const [editing, setEditing] = useState(false);
  const [used, setUsed] = useState('');
  const reason = lineChangeReason(line);
  const unit = line.part.unit;
  const parsed = parseQuantity(used, unit);
  const usedProblem =
    'problem' in parsed
      ? parsed.problem
      : parsed.value > line.planned
        ? `Used can be at most the planned ${formatQuantity(line.planned, unit)}. Plan more first.`
        : null;
  const base = { workOrderId: job.id, number: job.number, lineId: line.id, partNumber: line.part.number };

  return (
    <View style={[styles.card, { borderColor: colors.line, backgroundColor: colors.surface }]}>
      <View style={styles.row}>
        <View style={styles.grow}>
          <Text>{line.part.name}</Text>
          <Text variant="mono" color="muted" style={styles.small}>
            {line.part.number} · {line.store.name}
          </Text>
        </View>
        <StatusPill kind={stateLabel[line.state].kind} label={stateLabel[line.state].label} />
      </View>
      <Text variant="small" color="muted">
        Planned {formatQuantity(line.planned, unit)}
        {line.used !== null ? ` · used ${formatQuantity(line.used, unit)}` : ''}
        {line.local ? ' · saved on this phone' : ''}
      </Text>
      {editing ? (
        <View style={styles.gap}>
          <TextInput
            accessibilityLabel={`Quantity of ${line.part.name} used (${unit})`}
            value={used}
            onChangeText={setUsed}
            inputMode="decimal"
            keyboardType="decimal-pad"
            placeholder={unit}
            placeholderTextColor={colors.muted}
            style={[styles.input, { borderColor: colors.line, backgroundColor: colors.sunken, color: colors.text }]}
          />
          <Button
            label={'value' in parsed && parsed.value === 0 ? 'Save (releases the part)' : 'Save used quantity'}
            disabledReason={usedProblem}
            onPress={() => {
              if (!('value' in parsed)) return;
              save({ kind: 'part.use', ...base, usedQuantity: parsed.value });
              setEditing(false);
              setUsed('');
            }}
          />
          <Button variant="ghost" label="Cancel" onPress={() => setEditing(false)} />
        </View>
      ) : (
        <View style={styles.row}>
          <Button variant="ghost" label="Record used" style={styles.grow} disabledReason={reason} onPress={() => setEditing(true)} />
          <Button
            variant="ghost"
            label="Remove"
            style={styles.grow}
            disabledReason={reason}
            onPress={() => save({ kind: 'part.remove', ...base })}
          />
        </View>
      )}
    </View>
  );
}

/** Search a part, pick a store at the job's site that has it free, then a quantity. Needs signal (stock changes all the time). */
function PlanPart({ job, inventory, onDone, save }: { job: WorkOrder; inventory: InventoryApi; onDone: () => void; save: (c: PartChange) => void }) {
  const { colors } = useTheme();
  const [term, setTerm] = useState('');
  const [part, setPart] = useState<Part | null>(null);
  const [level, setLevel] = useState<StockLevel | null>(null);
  const [quantity, setQuantity] = useState('');
  const searching = term.trim().length >= 2;
  const [results, retryResults] = useLoad(() => (searching ? inventory.searchParts(term) : Promise.resolve([])), [term, searching, inventory]);
  const [stock, retryStock] = useLoad(() => (part ? inventory.stock(part.id, job.siteId) : Promise.resolve([])), [part, job.siteId, inventory]);

  if (part && level) {
    const parsed = parseQuantity(quantity, part.unit);
    const problem =
      'problem' in parsed
        ? parsed.problem
        : parsed.value <= 0
          ? 'Enter more than 0.'
          : parsed.value > level.available
            ? `Only ${formatQuantity(level.available, part.unit)} are free in ${level.store.name}. Plan less or choose another store.`
            : null;
    return (
      <View style={[styles.card, styles.gap, { borderColor: colors.line, backgroundColor: colors.surface }]}>
        <Text variant="strong">
          {part.name} from {level.store.name}
        </Text>
        <Text variant="small" color="muted">
          {formatQuantity(level.available, part.unit)} free{level.bin ? ` · bin ${level.bin}` : ''}
        </Text>
        <TextInput
          accessibilityLabel={`Quantity (${part.unit})`}
          value={quantity}
          onChangeText={setQuantity}
          inputMode="decimal"
          keyboardType="decimal-pad"
          placeholder={part.unit}
          placeholderTextColor={colors.muted}
          style={[styles.input, { borderColor: colors.line, backgroundColor: colors.sunken, color: colors.text }]}
        />
        <Button
          label="Plan part"
          disabledReason={problem}
          onPress={() => {
            if (!('value' in parsed)) return;
            save({
              kind: 'part.plan',
              workOrderId: job.id,
              number: job.number,
              localId: `local-${Date.now().toString(36)}`,
              part: { id: part.id, number: part.number, name: part.name, unit: part.unit },
              store: level.store,
              quantity: parsed.value,
            });
            onDone();
          }}
        />
        <Button variant="ghost" label="Choose another store" onPress={() => setLevel(null)} />
      </View>
    );
  }

  if (part) {
    return (
      <View style={[styles.card, styles.gap, { borderColor: colors.line, backgroundColor: colors.surface }]}>
        <Text variant="strong">Which store? ({part.name})</Text>
        {stock.status === 'error' && !stock.data ? (
          <View accessibilityRole="alert" style={styles.gap}>
            <Text style={{ color: colors.fault }}>Could not load the stock: {stock.error.message}</Text>
            <Button variant="ghost" label="Try again" onPress={retryStock} />
          </View>
        ) : !stock.data ? (
          <Text color="muted">Loading stock…</Text>
        ) : stock.data.length === 0 ? (
          <Text color="muted">No store at this job’s site stocks this part. Choose another part, or ask the planner to order it.</Text>
        ) : (
          stock.data.map((s) => (
            <Pressable
              key={s.store.id}
              accessibilityRole="button"
              accessibilityLabel={`${s.store.name}: ${formatQuantity(s.available, part.unit)} free`}
              onPress={() => setLevel(s)}
              style={[styles.choice, { borderColor: colors.line }]}
            >
              <Text style={styles.grow}>{s.store.name}</Text>
              <Text variant="mono" color={s.available > 0 ? 'ok' : 'muted'}>
                {formatQuantity(s.available, part.unit)} free
              </Text>
            </Pressable>
          ))
        )}
        <Button variant="ghost" label="Choose another part" onPress={() => setPart(null)} />
      </View>
    );
  }

  return (
    <View style={[styles.card, styles.gap, { borderColor: colors.line, backgroundColor: colors.surface }]}>
      <Text variant="strong">Add a part</Text>
      <TextInput
        accessibilityLabel="Search parts"
        value={term}
        onChangeText={setTerm}
        autoCorrect={false}
        placeholder="Part number or name"
        placeholderTextColor={colors.muted}
        style={[styles.input, { borderColor: colors.line, backgroundColor: colors.sunken, color: colors.text, fontFamily: fonts.sans }]}
      />
      {!searching ? (
        <Text variant="small" color="muted">
          Type at least 2 letters of the part number or name.
        </Text>
      ) : results.status === 'error' && !results.data ? (
        <View accessibilityRole="alert" style={styles.gap}>
          <Text style={{ color: colors.fault }}>Could not search the parts: {results.error.message}</Text>
          <Button variant="ghost" label="Try again" onPress={retryResults} />
        </View>
      ) : !results.data || results.status === 'loading' ? (
        <Text color="muted">Searching…</Text>
      ) : results.data.length === 0 ? (
        <Text color="muted">No part matches “{term.trim()}”. Check the number on the label.</Text>
      ) : (
        results.data.map((p) => (
          <Pressable
            key={p.id}
            accessibilityRole="button"
            accessibilityLabel={`${p.number}: ${p.name}`}
            onPress={() => setPart(p)}
            style={[styles.choice, { borderColor: colors.line }]}
          >
            <View style={styles.grow}>
              <Text>{p.name}</Text>
              <Text variant="mono" color="muted" style={styles.small}>
                {p.number}
              </Text>
            </View>
          </Pressable>
        ))
      )}
      <Button variant="ghost" label="Cancel" onPress={onDone} />
    </View>
  );
}

const styles = StyleSheet.create({
  pad: { paddingHorizontal: 16 },
  gap: { gap: 10 },
  row: { flexDirection: 'row', alignItems: 'center', gap: 8 },
  grow: { flex: 1 },
  small: { fontSize: 12 },
  card: { padding: 12, borderRadius: radiusLg, borderWidth: 1, gap: 8 },
  choice: { flexDirection: 'row', alignItems: 'center', gap: 8, minHeight: touchTarget, paddingHorizontal: 12, borderWidth: 1, borderRadius: radiusLg },
  input: { minHeight: touchTarget, borderWidth: 2, borderRadius: radiusLg, paddingHorizontal: 12, fontSize: 16, fontFamily: fonts.mono },
});
