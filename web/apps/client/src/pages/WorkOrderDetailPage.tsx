import { useState, type FormEvent } from 'react';
import { Link, useLocation, useParams } from 'react-router';
import { ApiError } from '../../../../shared/api/http';
import { errorText } from '../../../../shared/errors';
import { useLoad } from '../../../../shared/hooks';
import { Button, Dialog, Field, Notice, StatusPill } from '../../../../shared/ui';
import { useAssetApis } from '../api/context';
import { ACTION_LABELS, PRIORITY, WORK_STATUS, type Priority, type WorkAction, type WorkOrder } from '../api/workorders';
import { readOnlyReason, useMe } from '../me';
import { useLookups } from './assetFormat';
import { WorkOrderPartsCard } from './WorkOrderParts';
import { dueLabel } from './WorkOrdersPage';

const when = new Intl.DateTimeFormat('en-GB', { day: '2-digit', month: 'short', year: 'numeric', hour: '2-digit', minute: '2-digit' });
const fmt = (iso: string) => when.format(new Date(iso));
/** What the confirmation says after a move that needs no dialog: "WO-000001: work started." */
const DONE_TEXT: Record<'approve' | 'start' | 'resume' | 'close', string> = {
  approve: 'approved',
  start: 'work started',
  resume: 'work resumed',
  close: 'closed',
};
const hours = (minutes: number) => (minutes < 60 ? `${minutes} min` : `${Math.floor(minutes / 60)} h${minutes % 60 ? ` ${minutes % 60} min` : ''}`);

type Open = { kind: 'assign' } | { kind: 'reason'; action: 'hold' | 'cancel' | 'reopen' } | { kind: 'complete' } | { kind: 'edit' } | null;

export function WorkOrderDetailPage() {
  const { id = '' } = useParams();
  const { workorders } = useAssetApis();
  const [loaded, reload] = useLoad(() => workorders.get(id), [workorders, id]);
  // The latest copy from our own actions, so the page updates without waiting for a reload.
  const [latest, setLatest] = useState<WorkOrder | null>(null);
  const location = useLocation();
  const [message, setMessage] = useState<string | null>(() => (location.state as { message?: string } | null)?.message ?? null);
  const w = latest?.id === id ? latest : loaded.data;

  if (loaded.status === 'error' && !w) {
    return (
      <div className="page">
        <nav aria-label="Breadcrumb" className="crumbs"><Link to="/work-orders">Work orders</Link></nav>
        <Notice kind="error" action={<Button size="sm" onClick={reload}>Try again</Button>}>This work order didn't load: {loaded.error.message}</Notice>
      </div>
    );
  }
  if (!w) return <div className="page"><p className="muted" style={{ margin: 0 }}>Loading the work order…</p></div>;
  return <Detail w={w} onChange={(next, text) => { setLatest(next); setMessage(text); }} message={message} setMessage={setMessage} />;
}

function Detail({ w, onChange, message, setMessage }: { w: WorkOrder; onChange: (w: WorkOrder, message: string | null) => void; message: string | null; setMessage: (m: string | null) => void }) {
  const { workorders } = useAssetApis();
  const me = useMe();
  const { sites } = useLookups();
  const [open, setOpen] = useState<Open>(null);
  const [busy, setBusy] = useState<WorkAction | null>(null);
  const [error, setError] = useState<string | null>(null);
  const readOnly = readOnlyReason(me);
  const due = dueLabel(w);
  const status = WORK_STATUS[w.status];

  const done = (next: WorkOrder, text: string) => {
    setOpen(null);
    setError(null);
    onChange(next, text);
  };

  async function direct(action: 'approve' | 'start' | 'resume' | 'close') {
    setBusy(action);
    setError(null);
    setMessage(null);
    try {
      const next = await workorders.act(w.id, action);
      done(next, `${w.number}: ${DONE_TEXT[action]}.`);
    } catch (err) {
      setError(errorText(err, `${ACTION_LABELS[action]} didn't work.`));
    } finally {
      setBusy(null);
    }
  }

  const press = (action: WorkAction) => {
    if (action === 'assign') setOpen({ kind: 'assign' });
    else if (action === 'hold' || action === 'cancel' || action === 'reopen') setOpen({ kind: 'reason', action });
    else if (action === 'complete') setOpen({ kind: 'complete' });
    else void direct(action);
  };

  return (
    <div className="page">
      <nav aria-label="Breadcrumb" className="crumbs"><Link to="/work-orders">Work orders</Link><span aria-hidden="true">/</span><span aria-current="page">{w.number}</span></nav>
      <div className="page-head">
        <div style={{ flexGrow: 1, minWidth: 0 }}>
          <div style={{ display: 'flex', alignItems: 'center', gap: 8, flexWrap: 'wrap' }}>
            <span className="mono asset-tag">{w.number}</span>
            <StatusPill kind={status.kind}>{status.label}</StatusPill>
            <StatusPill kind={PRIORITY[w.priority].kind}>{PRIORITY[w.priority].label}</StatusPill>
            {w.scheduleId ? <span className="tag">PLANNED</span> : null}
          </div>
          <h1>{w.title}</h1>
          <p className="muted" style={{ margin: '4px 0 0' }}>
            <Link to={`/assets/${w.asset.id}`}><span className="mono">{w.asset.tag}</span> {w.asset.name}</Link>
            {' · '}{sites.find((s) => s.id === w.siteId)?.name ?? 'No site'}
            {' · '}<span className="mono" style={{ color: due.kind === 'fault' ? 'var(--fault)' : undefined }}>{w.dueOn && !w.overdue ? `Due ${due.text}` : due.text}</span>
          </p>
        </div>
        <Button disabledReason={readOnly ?? w.cannotEditReason} onClick={() => setOpen({ kind: 'edit' })}>Edit</Button>
      </div>

      {message ? <Notice kind="ok" action={<Button size="sm" onClick={() => setMessage(null)}>Dismiss</Button>}>{message}</Notice> : null}
      {error ? <Notice kind="error" action={<Button size="sm" onClick={() => setError(null)}>Dismiss</Button>}>{error}</Notice> : null}
      {w.status === 'on_hold' && w.holdReason ? <Notice kind="warn">On hold: {w.holdReason}</Notice> : null}
      {w.status === 'cancelled' && w.cancelReason ? <Notice kind="info">Cancelled: {w.cancelReason}</Notice> : null}

      <div className="card action-bar" role="group" aria-label="Move this work order">
        {w.actions.map((a) => (
          <Button key={a.action} size="sm" variant={a.cannotReason ? 'ghost' : a.action === 'cancel' ? 'danger' : 'primary'} busy={busy === a.action}
            disabledReason={readOnly ?? a.cannotReason} onClick={() => press(a.action)}>
            {ACTION_LABELS[a.action]}
          </Button>
        ))}
      </div>

      <div className="overview">
        <section className="card" aria-labelledby="wo-details">
          <div className="toolbar"><h2 id="wo-details" className="card-title">Details</h2></div>
          <dl className="kv-list">
            <div className="kv"><dt>Requested by</dt><dd>{w.requesterName}</dd></div>
            <div className="kv"><dt>Assigned to</dt><dd>{w.assignee?.name ?? 'Nobody yet'}</dd></div>
            <div className="kv"><dt>Raised</dt><dd className="mono">{fmt(w.createdAt)}</dd></div>
            <div className="kv"><dt>Labour</dt><dd className="mono">{w.labourMinutes ? hours(w.labourMinutes) : '–'}</dd></div>
            {w.completedAt ? <div className="kv"><dt>Completed</dt><dd>{fmt(w.completedAt)}{w.completedByName ? ` by ${w.completedByName}` : ''}</dd></div> : null}
          </dl>
          {w.description ? <p style={{ margin: 0, padding: '0 16px 16px', whiteSpace: 'pre-wrap' }}>{w.description}</p> : null}
        </section>
        <Checklist w={w} onChange={(next, text) => onChange(next, text)} />
      </div>

      <div className="overview">
        <NotesAndLabour w={w} onChange={(next, text) => onChange(next, text)} />
        <Timeline w={w} />
      </div>

      <WorkOrderPartsCard workOrderId={w.id} siteId={w.siteId} />

      {open?.kind === 'assign' ? <AssignDialog w={w} onClose={() => setOpen(null)} onDone={(next) => done(next, `${next.number} is assigned to ${next.assignee?.name ?? 'nobody'}.`)} /> : null}
      {open?.kind === 'reason' ? <ReasonDialog w={w} action={open.action} onClose={() => setOpen(null)} onDone={(next) => done(next, `${next.number} is ${WORK_STATUS[next.status].label.toLowerCase()}.`)} /> : null}
      {open?.kind === 'complete' ? <CompleteDialog w={w} onClose={() => setOpen(null)} onDone={(next) => done(next, `${next.number} is complete.`)} /> : null}
      {open?.kind === 'edit' ? <EditDialog w={w} onClose={() => setOpen(null)} onDone={(next) => done(next, `${next.number} is saved.`)} /> : null}
    </div>
  );
}

function Checklist({ w, onChange }: { w: WorkOrder; onChange: (w: WorkOrder, message: string | null) => void }) {
  const { workorders } = useAssetApis();
  const me = useMe();
  const [readings, setReadings] = useState<Record<string, string>>({});
  const [errors, setErrors] = useState<Record<string, string>>({});
  const [busy, setBusy] = useState<string | null>(null);
  const [step, setStep] = useState({ text: '', unit: '' });
  const [addError, setAddError] = useState<string | null>(null);
  const finished = !['requested', 'approved', 'assigned', 'in_progress', 'on_hold'].includes(w.status);
  const tickReason = readOnlyReason(me) ?? (w.status === 'in_progress' ? null : 'Start the work before ticking checklist steps.');
  const left = w.checklist.filter((c) => !c.done).length;

  async function tick(itemId: string, done: boolean, unit: string | null) {
    const raw = readings[itemId] ?? '';
    const reading = done && unit ? (raw.trim() === '' ? null : Number(raw)) : null;
    if (reading !== null && Number.isNaN(reading)) {
      setErrors({ ...errors, [itemId]: `Enter the reading as a number in ${unit}.` });
      return;
    }
    setBusy(itemId);
    setErrors({ ...errors, [itemId]: '' });
    try {
      onChange(await workorders.tick(w.id, itemId, done, reading), null);
    } catch (err) {
      setErrors({ ...errors, [itemId]: err instanceof ApiError ? err.field('reading') ?? err.message : errorText(err, 'That step could not be ticked.') });
    } finally {
      setBusy(null);
    }
  }

  async function add(e: FormEvent) {
    e.preventDefault();
    if (!step.text.trim()) {
      setAddError('Describe the step.');
      return;
    }
    try {
      onChange(await workorders.addChecklistItem(w.id, { text: step.text.trim(), unit: step.unit.trim() || null }), null);
      setStep({ text: '', unit: '' });
      setAddError(null);
    } catch (err) {
      setAddError(err instanceof ApiError ? err.field('text') ?? err.message : errorText(err, 'The step could not be added.'));
    }
  }

  return (
    <section className="card" aria-labelledby="wo-checklist">
      <div className="toolbar">
        <h2 id="wo-checklist" className="card-title" style={{ flexGrow: 1 }}>Checklist</h2>
        <span className="muted" style={{ fontSize: 13 }}>{w.checklist.length ? `${w.checklist.length - left} of ${w.checklist.length} done` : 'No steps'}</span>
      </div>
      {w.checklist.length === 0 ? <p className="muted" style={{ margin: 0, padding: 16 }}>No checklist for this work. Add steps if it helps.</p> : null}
      <ul className="checklist">
        {w.checklist.map((c) => (
          <li key={c.id}>
            <label className="check-row" title={tickReason ?? undefined} style={{ padding: 0 }}>
              <input type="checkbox" checked={c.done} disabled={Boolean(tickReason) || busy === c.id} onChange={() => tick(c.id, !c.done, c.unit)} />
              <span style={{ display: 'flex', flexDirection: 'column' }}>
                <span style={{ fontWeight: 600 }}>{c.text}</span>
                {c.done ? <span className="muted" style={{ fontSize: 12.5 }}>{c.reading !== null ? `${c.reading} ${c.unit ?? ''} · ` : ''}{c.doneByName}{c.doneAt ? `, ${fmt(c.doneAt)}` : ''}</span> : null}
              </span>
            </label>
            {c.needsReading && !c.done ? (
              <input className="input reading" aria-label={`Reading for ${c.text} (${c.unit})`} inputMode="decimal" placeholder={c.unit ?? ''}
                value={readings[c.id] ?? ''} disabled={Boolean(tickReason)} onChange={(e) => setReadings({ ...readings, [c.id]: e.target.value })} />
            ) : null}
            {errors[c.id] ? <span className="field-error" role="alert" style={{ flexBasis: '100%' }}>{errors[c.id]}</span> : null}
          </li>
        ))}
      </ul>
      {tickReason && w.checklist.length && !finished ? <p className="muted foot-note">{tickReason}</p> : null}
      {finished ? null : (
        <form className="add-field" onSubmit={add} noValidate>
          <Field label="New step" error={addError ?? undefined} style={{ flex: '2 1 200px' }}>
            <input className="input" value={step.text} onChange={(e) => setStep({ ...step, text: e.target.value })} />
          </Field>
          <Field label="Reading unit" hint="Optional, e.g. bar." style={{ flex: '1 1 120px' }}>
            <input className="input" value={step.unit} onChange={(e) => setStep({ ...step, unit: e.target.value })} />
          </Field>
          <Button type="submit" disabledReason={readOnlyReason(me)}>Add step</Button>
        </form>
      )}
    </section>
  );
}

function NotesAndLabour({ w, onChange }: { w: WorkOrder; onChange: (w: WorkOrder, message: string | null) => void }) {
  const { workorders } = useAssetApis();
  const me = useMe();
  const [note, setNote] = useState('');
  const [minutes, setMinutes] = useState('');
  const [labourNote, setLabourNote] = useState('');
  const [errors, setErrors] = useState<Record<string, string | undefined>>({});
  const readOnly = readOnlyReason(me);

  async function addNote(e: FormEvent) {
    e.preventDefault();
    if (!note.trim()) {
      setErrors({ note: 'Write the note first.' });
      return;
    }
    try {
      onChange(await workorders.addNote(w.id, note.trim()), 'Your note was added.');
      setNote('');
      setErrors({});
    } catch (err) {
      setErrors({ note: err instanceof ApiError ? err.field('text') ?? err.message : errorText(err, 'The note could not be added.') });
    }
  }

  async function addLabour(e: FormEvent) {
    e.preventDefault();
    const m = Number(minutes);
    if (!Number.isInteger(m) || m < 1) {
      setErrors({ minutes: 'Enter the time spent in whole minutes, e.g. 45.' });
      return;
    }
    try {
      onChange(await workorders.addLabour(w.id, m, labourNote.trim() || null), `${hours(m)} of labour was logged.`);
      setMinutes('');
      setLabourNote('');
      setErrors({});
    } catch (err) {
      setErrors({ minutes: err instanceof ApiError ? err.field('minutes') ?? err.message : errorText(err, 'The time could not be logged.') });
    }
  }

  return (
    <section className="card" aria-labelledby="wo-notes">
      <div className="toolbar"><h2 id="wo-notes" className="card-title">Notes and labour</h2></div>
      <form onSubmit={addNote} noValidate className="stack-form">
        <Field label="Add a note" error={errors.note}>
          <textarea className="input" rows={2} value={note} onChange={(e) => setNote(e.target.value)} />
        </Field>
        <div><Button type="submit" disabledReason={readOnly}>Add note</Button></div>
      </form>
      <form onSubmit={addLabour} noValidate className="stack-form" style={{ borderTop: '1px solid var(--line-soft)' }}>
        <div className="form-row">
          <Field label="Minutes worked" error={errors.minutes} style={{ flex: '1 1 120px' }}>
            <input className="input" inputMode="numeric" value={minutes} onChange={(e) => setMinutes(e.target.value)} />
          </Field>
          <Field label="What was done" hint="Optional." style={{ flex: '2 1 200px' }}>
            <input className="input" value={labourNote} onChange={(e) => setLabourNote(e.target.value)} />
          </Field>
        </div>
        <div><Button type="submit" disabledReason={readOnly}>Log labour</Button></div>
      </form>
    </section>
  );
}

/** Raised, notes, labour, completion and closing, newest first. Status changes made with a reason appear as their note. */
function Timeline({ w }: { w: WorkOrder }) {
  const events = [
    { at: w.createdAt, who: w.requesterName, what: 'Raised the work order' },
    ...w.notes.map((n) => ({ at: n.at, who: n.authorName, what: n.text })),
    ...w.labour.map((l) => ({ at: l.at, who: l.byName, what: `Logged ${hours(l.minutes)}${l.note ? `: ${l.note}` : ''}` })),
    ...(w.completedAt ? [{ at: w.completedAt, who: w.completedByName ?? '', what: 'Marked it complete' }] : []),
    ...(w.closedAt ? [{ at: w.closedAt, who: '', what: 'Closed' }] : []),
  ].sort((a, b) => b.at.localeCompare(a.at));
  return (
    <section className="card" aria-label="Timeline">
      <div className="toolbar"><h2 className="card-title">Timeline</h2></div>
      <ol className="history">
        {events.map((e, i) => (
          <li key={`${e.at}-${i}`}>
            <span className="mono muted" style={{ fontSize: 13, whiteSpace: 'nowrap' }}>{fmt(e.at)}</span>
            <span>{e.who ? <strong>{e.who} </strong> : null}<span className={e.who ? 'muted' : undefined}>{e.what}</span></span>
            <span />
          </li>
        ))}
      </ol>
    </section>
  );
}

function AssignDialog({ w, onClose, onDone }: { w: WorkOrder; onClose: () => void; onDone: (w: WorkOrder) => void }) {
  const { workorders } = useAssetApis();
  const [people, reload] = useLoad(() => workorders.assignees(w.asset.id), [workorders, w.asset.id]);
  const [choice, setChoice] = useState(w.assignee?.userId ?? '');
  const [error, setError] = useState<string | undefined>();
  const [formError, setFormError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  const rows = people.data ?? [];

  async function submit(e: FormEvent) {
    e.preventDefault();
    if (!choice) {
      setError('Choose who does the work.');
      return;
    }
    setBusy(true);
    try {
      onDone(await workorders.assign(w.id, choice));
    } catch (err) {
      if (err instanceof ApiError && err.field('assigneeId')) setError(err.field('assigneeId'));
      else setFormError(errorText(err, 'The work could not be assigned.'));
      setBusy(false);
    }
  }

  return (
    <Dialog title={`Assign ${w.number}`} description={`Only people whose roles let them complete work at ${w.asset.tag}'s site are listed.`} onClose={onClose}>
      <form onSubmit={submit} noValidate style={{ display: 'flex', flexDirection: 'column', gap: 16 }}>
        {formError ? <Notice kind="error">{formError}</Notice> : null}
        {people.status === 'error' ? <Notice kind="error" action={<Button size="sm" onClick={reload}>Try again</Button>}>People didn't load: {people.error.message}</Notice> : null}
        {people.status === 'ready' && rows.length === 0 ? <Notice kind="warn">Nobody can do work at this asset's site yet. Give someone a role with "Complete and sign off" there.</Notice> : null}
        <Field label="Technician" required error={error}>
          <select className="input" value={choice} onChange={(e) => { setChoice(e.target.value); setError(undefined); }}>
            <option value="">{people.status === 'loading' ? 'Loading people…' : 'Choose someone'}</option>
            {rows.map((p) => <option key={p.userId} value={p.userId}>{p.name}</option>)}
          </select>
        </Field>
        <div className="dialog-actions">
          <Button onClick={onClose}>Cancel</Button>
          <Button type="submit" variant="primary" busy={busy}>{busy ? 'Assigning…' : 'Assign'}</Button>
        </div>
      </form>
    </Dialog>
  );
}

const REASON_COPY = {
  hold: { title: 'Put on hold', hint: 'e.g. Waiting for parts', button: 'Put on hold' },
  cancel: { title: 'Cancel', hint: 'e.g. Raised twice; see WO-000012', button: 'Cancel work order' },
  reopen: { title: 'Reopen', hint: 'e.g. The leak came back', button: 'Reopen' },
};

function ReasonDialog({ w, action, onClose, onDone }: { w: WorkOrder; action: 'hold' | 'cancel' | 'reopen'; onClose: () => void; onDone: (w: WorkOrder) => void }) {
  const { workorders } = useAssetApis();
  const copy = REASON_COPY[action];
  const [reason, setReason] = useState('');
  const [error, setError] = useState<string | undefined>();
  const [formError, setFormError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);

  async function submit(e: FormEvent) {
    e.preventDefault();
    if (reason.trim().length < 3) {
      setError('Say why, in a few words. It goes on the timeline.');
      return;
    }
    setBusy(true);
    try {
      onDone(await workorders.withReason(w.id, action, reason.trim()));
    } catch (err) {
      if (err instanceof ApiError && err.field('reason')) setError(err.field('reason'));
      else setFormError(errorText(err, `${copy.title} didn't work.`));
      setBusy(false);
    }
  }

  return (
    <Dialog title={`${copy.title} ${w.number}?`} description="The reason is shown on the work order and to the people involved." onClose={onClose}>
      <form onSubmit={submit} noValidate style={{ display: 'flex', flexDirection: 'column', gap: 16 }}>
        {formError ? <Notice kind="error">{formError}</Notice> : null}
        <Field label="Reason" required error={error}>
          <textarea className="input" rows={3} value={reason} placeholder={copy.hint} onChange={(e) => { setReason(e.target.value); setError(undefined); }} />
        </Field>
        <div className="dialog-actions">
          <Button onClick={onClose}>Back</Button>
          <Button type="submit" variant={action === 'cancel' ? 'danger' : 'primary'} busy={busy}>{busy ? 'Saving…' : copy.button}</Button>
        </div>
      </form>
    </Dialog>
  );
}

function CompleteDialog({ w, onClose, onDone }: { w: WorkOrder; onClose: () => void; onDone: (w: WorkOrder) => void }) {
  const { workorders } = useAssetApis();
  const [note, setNote] = useState('');
  const [error, setError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  return (
    <Dialog title={`Complete ${w.number}?`} description="Someone who can close work checks it and closes it." onClose={onClose}>
      {error ? <Notice kind="error">{error}</Notice> : null}
      <Field label="What was done" hint="Optional. Added to the timeline.">
        <textarea className="input" rows={3} value={note} onChange={(e) => setNote(e.target.value)} />
      </Field>
      <div className="dialog-actions">
        <Button onClick={onClose}>Back</Button>
        <Button variant="primary" busy={busy} onClick={async () => {
          setBusy(true);
          try {
            onDone(await workorders.complete(w.id, note.trim() || null));
          } catch (err) {
            setError(errorText(err, 'The work could not be completed.'));
            setBusy(false);
          }
        }}>{busy ? 'Saving…' : 'Mark complete'}</Button>
      </div>
    </Dialog>
  );
}

function EditDialog({ w, onClose, onDone }: { w: WorkOrder; onClose: () => void; onDone: (w: WorkOrder) => void }) {
  const { workorders } = useAssetApis();
  const [form, setForm] = useState({ title: w.title, description: w.description, priority: w.priority, dueOn: w.dueOn ?? '' });
  const [errors, setErrors] = useState<Record<string, string | undefined>>({});
  const [formError, setFormError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);

  async function submit(e: FormEvent) {
    e.preventDefault();
    if (!form.title.trim()) {
      setErrors({ title: 'A work order needs a title.' });
      return;
    }
    setBusy(true);
    try {
      onDone(await workorders.edit(w.id, { title: form.title.trim(), description: form.description.trim(), priority: form.priority, dueOn: form.dueOn || null }));
    } catch (err) {
      if (err instanceof ApiError && Object.keys(err.fieldErrors).length) setErrors(Object.fromEntries(Object.entries(err.fieldErrors).map(([k, v]) => [k, v[0]])));
      else setFormError(errorText(err, 'The work order could not be saved.'));
      setBusy(false);
    }
  }

  return (
    <Dialog title={`Edit ${w.number}`} onClose={onClose}>
      <form onSubmit={submit} noValidate style={{ display: 'flex', flexDirection: 'column', gap: 16 }}>
        {formError ? <Notice kind="error">{formError}</Notice> : null}
        <Field label="Title" required error={errors.title}><input className="input" value={form.title} onChange={(e) => setForm({ ...form, title: e.target.value })} /></Field>
        <Field label="Details"><textarea className="input" rows={3} value={form.description} onChange={(e) => setForm({ ...form, description: e.target.value })} /></Field>
        <div className="form-row">
          <Field label="Priority" style={{ flex: '1 1 160px' }}>
            <select className="input" value={form.priority} onChange={(e) => setForm({ ...form, priority: e.target.value as Priority })}>
              {(['urgent', 'high', 'normal', 'low'] as Priority[]).map((p) => <option key={p} value={p}>{PRIORITY[p].label}</option>)}
            </select>
          </Field>
          <Field label="Due" error={errors.dueOn} style={{ flex: '1 1 160px' }}><input className="input" type="date" value={form.dueOn} onChange={(e) => setForm({ ...form, dueOn: e.target.value })} /></Field>
        </div>
        <div className="dialog-actions">
          <Button onClick={onClose}>Cancel</Button>
          <Button type="submit" variant="primary" busy={busy}>{busy ? 'Saving…' : 'Save'}</Button>
        </div>
      </form>
    </Dialog>
  );
}
