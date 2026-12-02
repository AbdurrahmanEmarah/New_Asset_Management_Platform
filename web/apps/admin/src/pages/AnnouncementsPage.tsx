import { useState, type FormEvent } from 'react';
import { ApiError } from '../../../../shared/api/http';
import { errorText } from '../../../../shared/errors';
import { useLoad } from '../../../../shared/hooks';
import { Button, Dialog, Field, Notice, StatusPill, type StatusKind } from '../../../../shared/ui';
import { useApi } from '../api/context';
import type { Announcement, AnnouncementLevel, AnnouncementState } from '../api/tenancy';
import { OWNER_ONLY, isPlatformOwner, useMe } from '../me';

const when = new Intl.DateTimeFormat('en-GB', { day: 'numeric', month: 'short', year: 'numeric', hour: '2-digit', minute: '2-digit' });
const STATE: Record<AnnouncementState, { label: string; kind: StatusKind }> = {
  scheduled: { label: 'Scheduled', kind: 'info' },
  live: { label: 'Live', kind: 'ok' },
  ended: { label: 'Ended', kind: 'none' },
};
export const ENDED = 'This announcement has ended, so it can\'t be changed. Create a new one instead.';

/** "2026-12-01T09:00:00Z" → "2026-12-01T09:00" for a datetime-local input (local time), and back. */
const toLocal = (iso: string) => {
  const d = new Date(iso);
  const pad = (n: number) => String(n).padStart(2, '0');
  return `${d.getFullYear()}-${pad(d.getMonth() + 1)}-${pad(d.getDate())}T${pad(d.getHours())}:${pad(d.getMinutes())}`;
};
const fromLocal = (v: string) => new Date(v).toISOString();

/** Announcements: messages shown at the top of client workspaces, to everyone or chosen clients. */
export function AnnouncementsPage() {
  const api = useApi();
  const me = useMe();
  const [list, reload] = useLoad(() => api.announcements(), [api]);
  const [editing, setEditing] = useState<Announcement | 'new' | null>(null);
  const [deleting, setDeleting] = useState<Announcement | null>(null);
  const [message, setMessage] = useState<string | null>(null);
  const ownerReason = isPlatformOwner(me) ? null : OWNER_ONLY;
  const rows = list.data ?? [];

  return (
    <div className="page">
      <div className="page-head">
        <div style={{ flexGrow: 1 }}>
          <div className="eyebrow">Platform · Announcements</div>
          <h1>Announcements</h1>
          <p className="muted" style={{ margin: '4px 0 0' }}>Shown as a banner at the top of client workspaces between their start and end. People can dismiss them.</p>
        </div>
        <Button variant="primary" disabledReason={ownerReason} onClick={() => { setEditing('new'); setMessage(null); }}>New announcement</Button>
      </div>
      {message ? <Notice kind="ok" action={<Button size="sm" onClick={() => setMessage(null)}>Dismiss</Button>}>{message}</Notice> : null}
      <section className="card" aria-label="Announcements">
        {list.status === 'error' ? <div style={{ padding: 16 }}><Notice kind="error" action={<Button size="sm" onClick={reload}>Try again</Button>}>Announcements didn't load: {list.error.message}</Notice></div> : null}
        {list.status === 'loading' && rows.length === 0 ? <p className="muted" role="status" style={{ padding: 16, margin: 0 }}>Loading announcements…</p> : null}
        {list.status === 'ready' && rows.length === 0 ? <div className="empty"><strong>No announcements</strong><span>Tell clients about maintenance windows or new features.</span></div> : null}
        {rows.length > 0 ? (
          <div className="table-scroll">
            <table className="data" style={{ minWidth: 820 }}>
              <thead><tr><th>Announcement</th><th>State</th><th>Clients</th><th>Shown</th><th style={{ textAlign: 'right' }}>Actions</th></tr></thead>
              <tbody>
                {rows.map((a) => {
                  const st = STATE[a.state as AnnouncementState] ?? { label: a.state, kind: 'none' as const };
                  const editReason = ownerReason ?? (a.state === 'ended' ? ENDED : null);
                  return (
                    <tr key={a.id}>
                      <td>
                        <strong>{a.title}</strong> {a.level === 'warn' ? <StatusPill kind="warn">Warning</StatusPill> : null}
                        <div className="muted" style={{ fontSize: 13 }}>{a.message}</div>
                      </td>
                      <td><StatusPill kind={st.kind}>{st.label}</StatusPill></td>
                      <td>{a.clients.length ? a.clients.map((c) => c.name).join(', ') : 'All clients'}</td>
                      <td style={{ whiteSpace: 'nowrap' }}>{when.format(new Date(a.startsAt))}<div className="muted" style={{ fontSize: 13 }}>{a.endsAt ? `until ${when.format(new Date(a.endsAt))}` : 'until removed'}</div></td>
                      <td>
                        <div className="row-actions">
                          <Button size="sm" aria-label={`Edit ${a.title}`} disabledReason={editReason} onClick={() => { setEditing(a); setMessage(null); }}>Edit</Button>
                          <Button size="sm" aria-label={`Delete ${a.title}`} disabledReason={ownerReason} onClick={() => { setDeleting(a); setMessage(null); }}>Delete</Button>
                        </div>
                      </td>
                    </tr>
                  );
                })}
              </tbody>
            </table>
          </div>
        ) : null}
      </section>
      {editing ? (
        <AnnouncementDialog announcement={editing === 'new' ? null : editing} onClose={() => setEditing(null)}
          onSaved={(a, created) => { setEditing(null); setMessage(created ? `"${a.title}" is ${a.state === 'live' ? 'live' : 'scheduled'}.` : `"${a.title}" is saved.`); reload(); }} />
      ) : null}
      {deleting ? <DeleteDialog announcement={deleting} onClose={() => setDeleting(null)} onDone={() => { setDeleting(null); setMessage(`"${deleting.title}" was deleted.`); reload(); }} /> : null}
    </div>
  );
}

function DeleteDialog({ announcement, onClose, onDone }: { announcement: Announcement; onClose: () => void; onDone: () => void }) {
  const api = useApi();
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  return (
    <Dialog title={`Delete "${announcement.title}"?`} onClose={onClose}>
      <div style={{ display: 'flex', flexDirection: 'column', gap: 16 }}>
        {error ? <Notice kind="error">{error}</Notice> : null}
        <p style={{ margin: 0 }}>It disappears from client workspaces straight away.</p>
        <div className="dialog-actions">
          <Button onClick={onClose}>Cancel</Button>
          <Button variant="danger" busy={busy} onClick={() => {
            setBusy(true);
            setError(null);
            api.deleteAnnouncement(announcement.id).then(onDone, (err: unknown) => { setError(errorText(err, 'The announcement could not be deleted.')); setBusy(false); });
          }}>Delete announcement</Button>
        </div>
      </div>
    </Dialog>
  );
}

type Errors = Partial<Record<'title' | 'message' | 'level' | 'clientIds' | 'startsAt' | 'endsAt', string>>;

function AnnouncementDialog({ announcement, onClose, onSaved }: { announcement: Announcement | null; onClose: () => void; onSaved: (a: Announcement, created: boolean) => void }) {
  const api = useApi();
  const [clients] = useLoad(() => api.listClients('all', ''), [api]);
  const [form, setForm] = useState({
    title: announcement?.title ?? '', message: announcement?.message ?? '', level: (announcement?.level ?? 'info') as AnnouncementLevel,
    everyone: announcement ? announcement.clients.length === 0 : true, clientIds: announcement?.clients.map((c) => c.id) ?? [],
    startsAt: toLocal(announcement?.startsAt ?? new Date().toISOString()), endsAt: announcement?.endsAt ? toLocal(announcement.endsAt) : '',
  });
  const [errors, setErrors] = useState<Errors>({});
  const [formError, setFormError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  const set = <K extends keyof typeof form>(k: K, v: (typeof form)[K], clear?: keyof Errors) => { setForm({ ...form, [k]: v }); if (clear) setErrors({ ...errors, [clear]: undefined }); };

  async function submit(e: FormEvent) {
    e.preventDefault();
    const found: Errors = {};
    if (!form.title.trim()) found.title = 'Give the announcement a title.';
    if (!form.message.trim()) found.message = 'Write the message people will read.';
    if (!form.everyone && form.clientIds.length === 0) found.clientIds = 'Choose at least one client, or show it to all clients.';
    if (!form.startsAt) found.startsAt = 'Choose when it starts.';
    if (form.endsAt && form.startsAt && form.endsAt <= form.startsAt) found.endsAt = 'The end must be after the start.';
    setErrors(found);
    setFormError(null);
    if (Object.keys(found).length) return;
    setBusy(true);
    const body = { title: form.title.trim(), message: form.message.trim(), level: form.level, clientIds: form.everyone ? [] : form.clientIds, startsAt: fromLocal(form.startsAt), endsAt: form.endsAt ? fromLocal(form.endsAt) : null };
    try {
      onSaved(announcement ? await api.updateAnnouncement(announcement.id, body) : await api.createAnnouncement(body), !announcement);
    } catch (err) {
      if (err instanceof ApiError && Object.keys(err.fieldErrors).length) {
        setErrors({ title: err.field('title'), message: err.field('message'), level: err.field('level'), clientIds: err.field('clientIds'), startsAt: err.field('startsAt'), endsAt: err.field('endsAt') });
      } else setFormError(errorText(err, 'The announcement could not be saved.'));
      setBusy(false);
    }
  }

  return (
    <Dialog title={announcement ? 'Edit announcement' : 'New announcement'} onClose={onClose}>
      <form onSubmit={submit} noValidate style={{ display: 'flex', flexDirection: 'column', gap: 14 }}>
        {formError ? <Notice kind="error">{formError}</Notice> : null}
        <Field label="Title" required error={errors.title}>
          <input className="input" value={form.title} onChange={(e) => set('title', e.target.value, 'title')} />
        </Field>
        <Field label="Message" required error={errors.message}>
          <textarea className="input" rows={3} value={form.message} onChange={(e) => set('message', e.target.value, 'message')} />
        </Field>
        <fieldset className="radio-group">
          <legend>Level</legend>
          <label><input type="radio" name="level" checked={form.level === 'info'} onChange={() => set('level', 'info')} /> Information</label>
          <label><input type="radio" name="level" checked={form.level === 'warn'} onChange={() => set('level', 'warn')} /> Warning (shown first, in amber)</label>
          {errors.level ? <span className="field-error">{errors.level}</span> : null}
        </fieldset>
        <fieldset className="radio-group">
          <legend>Clients</legend>
          <label><input type="radio" name="everyone" checked={form.everyone} onChange={() => set('everyone', true, 'clientIds')} /> All clients</label>
          <label><input type="radio" name="everyone" checked={!form.everyone} onChange={() => set('everyone', false)} /> Only these clients</label>
          {!form.everyone ? (
            <div className="client-picks">
              {clients.status === 'loading' ? <span className="muted">Loading clients…</span> : null}
              {clients.status === 'error' ? <Notice kind="error">Clients didn't load: {clients.error.message}</Notice> : null}
              {(clients.data ?? []).map((c) => (
                <label key={c.id}>
                  <input type="checkbox" checked={form.clientIds.includes(c.id)}
                    onChange={(e) => set('clientIds', e.target.checked ? [...form.clientIds, c.id] : form.clientIds.filter((x) => x !== c.id), 'clientIds')} /> {c.name}
                </label>
              ))}
            </div>
          ) : null}
          {errors.clientIds ? <span className="field-error">{errors.clientIds}</span> : null}
        </fieldset>
        <div style={{ display: 'flex', gap: 12, flexWrap: 'wrap' }}>
          <Field label="Starts" required error={errors.startsAt} style={{ flex: '1 1 200px' }}>
            <input className="input" type="datetime-local" value={form.startsAt} onChange={(e) => set('startsAt', e.target.value, 'startsAt')} />
          </Field>
          <Field label="Ends" error={errors.endsAt} hint="Leave empty to show it until you delete it." style={{ flex: '1 1 200px' }}>
            <input className="input" type="datetime-local" value={form.endsAt} onChange={(e) => set('endsAt', e.target.value, 'endsAt')} />
          </Field>
        </div>
        <span className="field-hint">Times are in your browser's time zone.</span>
        <div className="dialog-actions">
          <Button onClick={onClose}>Cancel</Button>
          <Button type="submit" variant="primary" busy={busy}>{busy ? 'Saving…' : announcement ? 'Save announcement' : 'Publish'}</Button>
        </div>
      </form>
    </Dialog>
  );
}
