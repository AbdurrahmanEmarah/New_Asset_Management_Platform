import { useState, type FormEvent } from 'react';
import { ApiError } from '../../../../shared/api/http';
import { errorText } from '../../../../shared/errors';
import { Button, Dialog, Field, Notice } from '../../../../shared/ui';
import { useAssetApis } from '../api/context';
import type { AssetRef, ChecklistInput, Priority, WorkOrder } from '../api/workorders';
import { PRIORITY } from '../api/workorders';
import { AssetPicker } from './AssetFormPage';

/** "New work order" (choose the asset) and "Report a fault" (asset prefilled). */
export function RaiseWorkOrderDialog({ asset, onClose, onRaised }: { asset?: AssetRef; onClose: () => void; onRaised: (w: WorkOrder) => void }) {
  const { workorders } = useAssetApis();
  const [picked, setPicked] = useState<AssetRef | null>(asset ?? null);
  const [title, setTitle] = useState('');
  const [description, setDescription] = useState('');
  const [priority, setPriority] = useState<Priority>('normal');
  const [dueOn, setDueOn] = useState('');
  const [steps, setSteps] = useState<ChecklistInput[]>([]);
  const [errors, setErrors] = useState<Record<string, string | undefined>>({});
  const [formError, setFormError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);

  async function submit(e: FormEvent) {
    e.preventDefault();
    const found: Record<string, string> = {};
    if (!picked) found.assetId = 'Choose the asset this is about.';
    if (!title.trim()) found.title = 'Say what is wrong, e.g. "Water leak above the server room".';
    setErrors(found);
    setFormError(null);
    if (Object.keys(found).length || !picked) return;
    setBusy(true);
    try {
      onRaised(await workorders.raise({
        assetId: picked.id, title: title.trim(), description: description.trim(), priority, dueOn: dueOn || null,
        checklist: steps.filter((s) => s.text.trim()).map((s) => ({ text: s.text.trim(), unit: s.unit?.trim() || null })),
      }));
    } catch (err) {
      if (err instanceof ApiError && Object.keys(err.fieldErrors).length) setErrors(Object.fromEntries(Object.entries(err.fieldErrors).map(([k, v]) => [k, v[0]])));
      else setFormError(errorText(err, 'The work order could not be raised.'));
      setBusy(false);
    }
  }

  return (
    <Dialog title={asset ? `Report a fault on ${asset.tag}` : 'New work order'}
      description="It starts as a request. Someone who can approve work approves it, then it is assigned and done." onClose={onClose}>
      <form onSubmit={submit} noValidate style={{ display: 'flex', flexDirection: 'column', gap: 16 }}>
        {formError ? <Notice kind="error">{formError}</Notice> : null}
        {asset ? (
          <p style={{ margin: 0 }}><span className="mono">{asset.tag}</span> {asset.name}</p>
        ) : (
          <AssetPicker label="Asset" required value={picked} error={errors.assetId} onChange={(a) => { setPicked(a); setErrors({ ...errors, assetId: undefined }); }} />
        )}
        <Field label="What is wrong" required error={errors.title}>
          <input className="input" value={title} onChange={(e) => { setTitle(e.target.value); setErrors({ ...errors, title: undefined }); }} />
        </Field>
        <Field label="Details" hint="Optional. Where exactly, what you saw, since when." error={errors.description}>
          <textarea className="input" rows={3} value={description} onChange={(e) => setDescription(e.target.value)} />
        </Field>
        <div className="form-row">
          <Field label="Priority" error={errors.priority} style={{ flex: '1 1 160px' }}>
            <select className="input" value={priority} onChange={(e) => setPriority(e.target.value as Priority)}>
              {(['urgent', 'high', 'normal', 'low'] as Priority[]).map((p) => <option key={p} value={p}>{PRIORITY[p].label}</option>)}
            </select>
          </Field>
          <Field label="Due" hint="Optional." error={errors.dueOn} style={{ flex: '1 1 160px' }}>
            <input className="input" type="date" value={dueOn} onChange={(e) => setDueOn(e.target.value)} />
          </Field>
        </div>
        <ChecklistEditor steps={steps} onChange={setSteps} />
        <div className="dialog-actions">
          <Button onClick={onClose}>Cancel</Button>
          <Button type="submit" variant="primary" busy={busy}>{busy ? 'Sending…' : asset ? 'Report fault' : 'Raise work order'}</Button>
        </div>
      </form>
    </Dialog>
  );
}

/** Checklist steps; a step with a unit asks for a reading when it is ticked. */
export function ChecklistEditor({ steps, onChange, label = 'Checklist (optional)' }: { steps: ChecklistInput[]; onChange: (s: ChecklistInput[]) => void; label?: string }) {
  return (
    <fieldset className="editor-group">
      <legend>{label}</legend>
      {steps.map((s, i) => (
        <div key={i} className="step-row">
          <input className="input" aria-label={`Step ${i + 1}`} value={s.text} placeholder="e.g. Check refrigerant pressure"
            onChange={(e) => onChange(steps.map((x, j) => (j === i ? { ...x, text: e.target.value } : x)))} />
          <input className="input" aria-label={`Reading unit for step ${i + 1}`} value={s.unit ?? ''} placeholder="Unit, e.g. bar"
            onChange={(e) => onChange(steps.map((x, j) => (j === i ? { ...x, unit: e.target.value || null } : x)))} />
          <Button size="sm" variant="danger" aria-label={`Remove step ${i + 1}`} onClick={() => onChange(steps.filter((_, j) => j !== i))}>×</Button>
        </div>
      ))}
      <span className="field-hint">Give a step a unit when it needs a reading, e.g. bar or A.</span>
      <div><Button size="sm" onClick={() => onChange([...steps, { text: '', unit: null }])}>+ Add step</Button></div>
    </fieldset>
  );
}
