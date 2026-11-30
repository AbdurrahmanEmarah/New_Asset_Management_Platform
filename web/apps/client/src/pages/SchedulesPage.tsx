import { useState, type FormEvent } from 'react';
import { ApiError } from '../../../../shared/api/http';
import { errorText } from '../../../../shared/errors';
import { useLoad } from '../../../../shared/hooks';
import { Button, Dialog, Field, Notice, PlusIcon, StatusPill } from '../../../../shared/ui';
import type { AssetRef } from '../api/assets';
import { useAssetApis } from '../api/context';
import { INTERVAL_LABELS, PRIORITY, intervalText, type IntervalUnit, type Priority, type Schedule, type ScheduleInput } from '../api/workorders';
import { needs, useMe } from '../me';
import { AssetPicker } from './AssetFormPage';
import { formatDate, useLookups } from './assetFormat';
import { ChecklistEditor } from './RaiseWorkOrderDialog';
import { ConfirmDialog } from './UserDialogs';

/** Settings › Maintenance schedules: planned work raised automatically when it falls due. */
export function SchedulesPage() {
  const { workorders, catalog } = useAssetApis();
  const me = useMe();
  const [schedules, reload] = useLoad(() => workorders.schedules(), [workorders]);
  const [types] = useLoad(() => catalog.types(true), [catalog]);
  const { sites } = useLookups();
  const [editing, setEditing] = useState<Schedule | 'new' | null>(null);
  const [deleting, setDeleting] = useState<Schedule | null>(null);
  const [message, setMessage] = useState<string | null>(null);
  const [error, setError] = useState<string | null>(null);
  const manageReason = needs(me, 'pm.manage', 'change maintenance schedules');
  const rows = schedules.data ?? [];

  const target = (s: Schedule) => s.assetId
    ? null
    : `Every ${types.data?.find((t) => t.id === s.assetTypeId)?.name ?? 'asset of a type'} at ${sites.find((x) => x.id === s.siteId)?.name ?? 'a site'}`;

  async function togglePause(s: Schedule) {
    setError(null);
    try {
      const saved = await workorders.updateSchedule(s.id, { ...toInput(s), active: !s.active });
      setMessage(saved.active ? `"${saved.title}" is running again.` : `"${saved.title}" is paused. No new work orders are raised until you resume it.`);
      reload();
    } catch (err) {
      setError(errorText(err, 'The schedule could not be changed.'));
    }
  }

  return (
    <div className="page">
      <div className="page-head">
        <div style={{ flexGrow: 1 }}>
          <div className="eyebrow">Settings · Maintenance schedules</div>
          <h1>Maintenance schedules</h1>
          <p className="muted" style={{ margin: '4px 0 0' }}>Planned work, raised as a work order a set number of days before it is due. Checked every hour.</p>
        </div>
        <Button variant="primary" disabledReason={manageReason} onClick={() => { setEditing('new'); setMessage(null); }}><PlusIcon /> New schedule</Button>
      </div>
      {message ? <Notice kind="ok" action={<Button size="sm" onClick={() => setMessage(null)}>Dismiss</Button>}>{message}</Notice> : null}
      {error ? <Notice kind="error">{error}</Notice> : null}

      <section className="card" aria-label="Schedules">
        {schedules.status === 'error' ? <div style={{ padding: 16 }}><Notice kind="error" action={<Button size="sm" onClick={reload}>Try again</Button>}>Schedules didn't load: {schedules.error.message}</Notice></div> : null}
        {schedules.status === 'loading' && rows.length === 0 ? <p className="muted" style={{ padding: 16, margin: 0 }}>Loading schedules…</p> : null}
        {schedules.status === 'ready' && rows.length === 0 ? <div className="empty"><strong>No maintenance schedules yet</strong><span>Add one for each recurring job, e.g. a quarterly chiller service.</span></div> : null}
        {rows.length > 0 ? (
          <div className="table-scroll">
            <table className="data" style={{ minWidth: 900 }}>
              <thead><tr><th>Schedule</th><th>For</th><th>How often</th><th>Next due</th><th>Status</th><th style={{ textAlign: 'right' }}>Actions</th></tr></thead>
              <tbody>
                {rows.map((s) => (
                  <tr key={s.id}>
                    <td>
                      <div style={{ display: 'flex', flexDirection: 'column' }}>
                        <strong>{s.title}</strong>
                        <span className="muted" style={{ fontSize: 12.5 }}>{PRIORITY[s.priority].label} priority · raised {s.leadDays} day{s.leadDays === 1 ? '' : 's'} ahead{s.autoApprove ? ' · approved automatically' : ''}</span>
                      </div>
                    </td>
                    <td>{target(s) ?? <ScheduleAsset id={s.assetId!} />}</td>
                    <td>{intervalText(s)}</td>
                    <td className="mono">{s.nextDueOn ? formatDate(s.nextDueOn) : s.unit === 'meter' ? 'By meter' : '–'}</td>
                    <td>
                      <div style={{ display: 'flex', flexDirection: 'column', alignItems: 'flex-start', gap: 4 }}>
                        <StatusPill kind={s.active ? 'ok' : 'none'}>{s.active ? 'Running' : 'Paused'}</StatusPill>
                        {s.openWorkOrders ? <span className="muted" style={{ fontSize: 12 }}>{s.openWorkOrders} open work order{s.openWorkOrders === 1 ? '' : 's'}</span> : null}
                      </div>
                    </td>
                    <td>
                      <div className="row-actions">
                        <Button size="sm" aria-label={`Edit ${s.title}`} disabledReason={manageReason} onClick={() => { setEditing(s); setMessage(null); }}>Edit</Button>
                        <Button size="sm" aria-label={`${s.active ? 'Pause' : 'Resume'} ${s.title}`} disabledReason={manageReason} onClick={() => togglePause(s)}>{s.active ? 'Pause' : 'Resume'}</Button>
                        <Button size="sm" variant="danger" aria-label={`Delete ${s.title}`} disabledReason={manageReason} onClick={() => setDeleting(s)}>Delete</Button>
                      </div>
                    </td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        ) : null}
      </section>

      {editing ? (
        <ScheduleDialog schedule={editing === 'new' ? null : editing} onClose={() => setEditing(null)}
          onSaved={(s, created) => { setEditing(null); setMessage(created ? `"${s.title}" was added.` : `"${s.title}" is saved.`); reload(); }} />
      ) : null}
      {deleting ? (
        <ConfirmDialog title={`Delete "${deleting.title}"?`} action="Delete schedule" danger onClose={() => setDeleting(null)}
          description="No more work orders are raised from it. Work orders it already raised stay."
          run={async () => { await workorders.deleteSchedule(deleting.id); setDeleting(null); setMessage(`"${deleting.title}" was deleted.`); reload(); }} />
      ) : null}
    </div>
  );
}

function ScheduleAsset({ id }: { id: string }) {
  const { assets } = useAssetApis();
  const [asset] = useLoad(() => assets.get(id), [assets, id]);
  return asset.data ? <span><span className="mono">{asset.data.tag}</span> {asset.data.name}</span> : <span className="muted">One asset</span>;
}

function toInput(s: Schedule): ScheduleInput {
  return {
    title: s.title, description: s.description, assetId: s.assetId, assetTypeId: s.assetTypeId, siteId: s.siteId, every: s.every, unit: s.unit,
    meterUnit: s.meterUnit, leadDays: s.leadDays, priority: s.priority, autoApprove: s.autoApprove, checklist: s.checklist, firstDueOn: s.nextDueOn, active: s.active,
  };
}

const BLANK: ScheduleInput = {
  title: '', description: '', assetId: null, assetTypeId: null, siteId: null, every: 3, unit: 'months', meterUnit: null,
  leadDays: 7, priority: 'normal', autoApprove: true, checklist: [], firstDueOn: null, active: true,
};

function ScheduleDialog({ schedule, onClose, onSaved }: { schedule: Schedule | null; onClose: () => void; onSaved: (s: Schedule, created: boolean) => void }) {
  const { workorders, catalog, assets } = useAssetApis();
  const [types] = useLoad(() => catalog.types(false), [catalog]);
  const { sites } = useLookups();
  const [form, setForm] = useState<ScheduleInput>(() => (schedule ? toInput(schedule) : BLANK));
  const [target, setTarget] = useState<'asset' | 'type'>(schedule && !schedule.assetId ? 'type' : 'asset');
  const [asset, setAsset] = useState<AssetRef | null>(null);
  const [existingAsset] = useLoad(() => (schedule?.assetId ? assets.get(schedule.assetId) : Promise.resolve(null)), [assets, schedule?.assetId]);
  const shownAsset = asset ?? (form.assetId && existingAsset.data ? { id: existingAsset.data.id, tag: existingAsset.data.tag, name: existingAsset.data.name } : null);
  const [errors, setErrors] = useState<Record<string, string | undefined>>({});
  const [formError, setFormError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  const set = (patch: Partial<ScheduleInput>) => setForm((f) => ({ ...f, ...patch }));

  async function submit(e: FormEvent) {
    e.preventDefault();
    const found: Record<string, string> = {};
    if (!form.title.trim()) found.title = 'Give the schedule a title, e.g. "Quarterly service".';
    if (target === 'asset' && !form.assetId) found.assetId = 'Choose the asset.';
    if (target === 'type' && !form.assetTypeId) found.assetTypeId = 'Choose the asset type.';
    if (target === 'type' && !form.siteId) found.siteId = 'Choose the site.';
    if (!Number.isInteger(form.every) || form.every < 1) found.every = 'Use a whole number of 1 or more.';
    if (form.unit === 'meter' && !form.meterUnit?.trim()) found.meterUnit = 'Say which meter, e.g. km or hours.';
    setErrors(found);
    setFormError(null);
    if (Object.keys(found).length) return;
    const body: ScheduleInput = {
      ...form, title: form.title.trim(),
      assetId: target === 'asset' ? form.assetId : null,
      assetTypeId: target === 'type' ? form.assetTypeId : null,
      siteId: target === 'type' ? form.siteId : null,
      meterUnit: form.unit === 'meter' ? form.meterUnit?.trim() ?? null : null,
      checklist: form.checklist.filter((c) => c.text.trim()),
    };
    setBusy(true);
    try {
      onSaved(schedule ? await workorders.updateSchedule(schedule.id, body) : await workorders.createSchedule(body), !schedule);
    } catch (err) {
      if (err instanceof ApiError && Object.keys(err.fieldErrors).length) setErrors(Object.fromEntries(Object.entries(err.fieldErrors).map(([k, v]) => [k, v[0]])));
      else setFormError(errorText(err, 'The schedule could not be saved.'));
      setBusy(false);
    }
  }

  return (
    <Dialog title={schedule ? `Edit "${schedule.title}"` : 'New maintenance schedule'} description="A work order is raised this many days before each due date." onClose={onClose}>
      <form onSubmit={submit} noValidate className="template-form">
        {formError ? <Notice kind="error">{formError}</Notice> : null}
        <Field label="Title" required error={errors.title}><input className="input" value={form.title} onChange={(e) => set({ title: e.target.value })} /></Field>
        <Field label="Instructions" hint="Optional. Copied into each work order."><textarea className="input" rows={2} value={form.description} onChange={(e) => set({ description: e.target.value })} /></Field>

        <div className="segmented" role="radiogroup" aria-label="Schedule for">
          <button type="button" role="radio" aria-checked={target === 'asset'} onClick={() => setTarget('asset')}>One asset</button>
          <button type="button" role="radio" aria-checked={target === 'type'} onClick={() => setTarget('type')}>Every asset of a type at a site</button>
        </div>
        {target === 'asset' ? (
          <AssetPicker label="Asset" required value={shownAsset} error={errors.assetId} onChange={(a) => { setAsset(a); set({ assetId: a?.id ?? null }); setErrors({ ...errors, assetId: undefined }); }} />
        ) : (
          <div className="form-row">
            <Field label="Asset type" required error={errors.assetTypeId} style={{ flex: '1 1 200px' }}>
              <select className="input" value={form.assetTypeId ?? ''} onChange={(e) => set({ assetTypeId: e.target.value || null })}>
                <option value="">Choose a type</option>
                {(types.data ?? []).map((t) => <option key={t.id} value={t.id}>{t.name}</option>)}
              </select>
            </Field>
            <Field label="Site" required error={errors.siteId} style={{ flex: '1 1 200px' }}>
              <select className="input" value={form.siteId ?? ''} onChange={(e) => set({ siteId: e.target.value || null })}>
                <option value="">Choose a site</option>
                {sites.filter((s) => s.isActive).map((s) => <option key={s.id} value={s.id}>{s.name}</option>)}
              </select>
            </Field>
          </div>
        )}

        <div className="form-row">
          <Field label="Every" required error={errors.every} style={{ flex: '1 1 100px' }}>
            <input className="input" inputMode="numeric" value={String(form.every)} onChange={(e) => set({ every: Number(e.target.value) })} />
          </Field>
          <Field label="Unit" style={{ flex: '1 1 140px' }}>
            <select className="input" value={form.unit} onChange={(e) => set({ unit: e.target.value as IntervalUnit })}>
              {(Object.keys(INTERVAL_LABELS) as IntervalUnit[]).map((u) => <option key={u} value={u}>{INTERVAL_LABELS[u]}</option>)}
            </select>
          </Field>
          {form.unit === 'meter' ? (
            <Field label="Meter" required error={errors.meterUnit} hint="e.g. km or hours" style={{ flex: '1 1 120px' }}>
              <input className="input" value={form.meterUnit ?? ''} onChange={(e) => set({ meterUnit: e.target.value })} />
            </Field>
          ) : (
            <Field label="First due" error={errors.firstDueOn} style={{ flex: '1 1 160px' }}>
              <input className="input" type="date" value={form.firstDueOn ?? ''} onChange={(e) => set({ firstDueOn: e.target.value || null })} />
            </Field>
          )}
        </div>
        <div className="form-row">
          <Field label="Raise this many days ahead" error={errors.leadDays} style={{ flex: '1 1 160px' }}>
            <input className="input" inputMode="numeric" value={String(form.leadDays)} onChange={(e) => set({ leadDays: Number(e.target.value) })} />
          </Field>
          <Field label="Priority" style={{ flex: '1 1 160px' }}>
            <select className="input" value={form.priority} onChange={(e) => set({ priority: e.target.value as Priority })}>
              {(['urgent', 'high', 'normal', 'low'] as Priority[]).map((p) => <option key={p} value={p}>{PRIORITY[p].label}</option>)}
            </select>
          </Field>
        </div>
        <label className="check-row"><input type="checkbox" checked={form.autoApprove} onChange={(e) => set({ autoApprove: e.target.checked })} />Approve its work orders automatically</label>
        <label className="check-row"><input type="checkbox" checked={form.active} onChange={(e) => set({ active: e.target.checked })} />Running (untick to pause)</label>
        <ChecklistEditor label="Checklist for each work order" steps={form.checklist} onChange={(checklist) => set({ checklist })} />
        <div className="dialog-actions">
          <Button onClick={onClose}>Cancel</Button>
          <Button type="submit" variant="primary" busy={busy}>{busy ? 'Saving…' : schedule ? 'Save schedule' : 'Add schedule'}</Button>
        </div>
      </form>
    </Dialog>
  );
}
