import { useState } from 'react';
import { Link } from 'react-router';
import { saveFile } from '../../../../shared/api/http';
import { errorText } from '../../../../shared/errors';
import { useDebounced, useLoad } from '../../../../shared/hooks';
import { Button, Notice, StatusPill, type StatusKind } from '../../../../shared/ui';
import { AUDIT_ACTION_PREFIXES, PERMISSIONS, type ActorKind, type AuditEntry, type AuditFilters } from '../api/access';
import { useApi } from '../api/context';
import { can, useMe } from '../me';

export const AUDIT_PAGE = 50;
const KINDS: Record<ActorKind, { label: string; kind: StatusKind }> = {
  user: { label: 'Person', kind: 'none' },
  support: { label: 'Support', kind: 'warn' },
  platform: { label: 'Platform', kind: 'info' },
  system: { label: 'System', kind: 'none' },
};
const SUBJECT_TYPES = ['asset', 'asset_type', 'document', 'work_order', 'pm_schedule', 'part', 'store', 'purchase_request', 'user', 'role', 'site', 'support_pass'];
const when = new Intl.DateTimeFormat('en-GB', { day: 'numeric', month: 'short', year: 'numeric', hour: '2-digit', minute: '2-digit' });
const LINKS: Record<string, (id: string) => string> = {
  asset: (id) => `/assets/${id}`,
  work_order: (id) => `/work-orders/${id}`,
  part: (id) => `/inventory/parts/${id}`,
  purchase_request: (id) => `/inventory/purchases/${id}`,
};

/** Settings › Audit log: every change in the company, newest first, with filters, "Load more" and a CSV export. */
export function AuditLogPage() {
  const api = useApi();
  const me = useMe();
  const allowed = can(me, PERMISSIONS.viewAudit) || Boolean(me.supportSession);
  const [form, setForm] = useState({ actor: '', actorKind: '', action: '', subjectType: '', subjectId: '', supportOnly: false, from: '', to: '' });
  const actor = useDebounced(form.actor.trim());
  const subjectId = useDebounced(form.subjectId.trim());
  const filters: AuditFilters = {
    actor: actor || undefined, actorKind: (form.actorKind || null) as ActorKind | null, action: form.action || null, subjectType: form.subjectType || null,
    subjectId: subjectId || undefined, supportOnly: form.supportOnly || undefined, from: form.from || null, to: form.to || null,
  };
  const key = JSON.stringify(filters);
  const [first, reload] = useLoad(() => (allowed ? api.audit({ ...filters, take: AUDIT_PAGE }) : Promise.resolve([])), [api, key, allowed]);
  const [more, setMore] = useState<{ key: string; entries: AuditEntry[]; done: boolean } | null>(null);
  const [loadingMore, setLoadingMore] = useState(false);
  const [moreError, setMoreError] = useState<string | null>(null);
  const [exporting, setExporting] = useState(false);
  const [exportError, setExportError] = useState<string | null>(null);
  const extra = more?.key === key ? more : null;
  const entries = [...(first.data ?? []), ...(extra?.entries ?? [])];
  const done = extra ? extra.done : (first.data?.length ?? 0) < AUDIT_PAGE;
  const set = (k: keyof typeof form, v: string | boolean) => { setForm({ ...form, [k]: v }); setMoreError(null); setExportError(null); };
  const dateProblem = form.from && form.to && form.from > form.to ? 'The start must be on or before the end.' : null;

  if (!allowed) {
    return (
      <div className="page">
        <h1>Audit log</h1>
        <Notice kind="info">You need the {PERMISSIONS.viewAudit} permission to see the audit log. Ask an Admin.</Notice>
      </div>
    );
  }

  const loadMore = async () => {
    const last = entries[entries.length - 1];
    if (!last) return;
    setLoadingMore(true);
    setMoreError(null);
    try {
      const next = await api.audit({ ...filters, take: AUDIT_PAGE, before: last.id });
      setMore({ key, entries: [...(extra?.entries ?? []), ...next], done: next.length < AUDIT_PAGE });
    } catch (err) {
      setMoreError(`More entries didn't load: ${errorText(err, 'try again.')}`);
    } finally {
      setLoadingMore(false);
    }
  };
  const exportCsv = async () => {
    setExporting(true);
    setExportError(null);
    try {
      saveFile(await api.auditExport(filters));
    } catch (err) {
      setExportError(errorText(err, 'The export did not work.'));
    } finally {
      setExporting(false);
    }
  };
  const filtered = Object.values(form).some(Boolean);

  return (
    <div className="page">
      <div className="page-head">
        <div style={{ flexGrow: 1 }}>
          <div className="eyebrow">Settings · Audit log</div>
          <h1>Audit log</h1>
          <p className="muted" style={{ margin: '4px 0 0' }}>Every change in your workspace, including everything platform support does under a support pass. Entries can't be edited or deleted.</p>
        </div>
        <Button busy={exporting} disabledReason={dateProblem} onClick={() => void exportCsv()}>{exporting ? 'Exporting…' : 'Export CSV'}</Button>
      </div>
      {exportError ? <Notice kind="error" action={<Button size="sm" onClick={() => setExportError(null)}>Dismiss</Button>}>{exportError}</Notice> : null}

      <section className="card" aria-label="Audit entries">
        <div className="toolbar register-filters">
          <label className="inline-field">Who
            <input className="input" style={{ maxWidth: 180 }} value={form.actor} placeholder="Name contains" onChange={(e) => set('actor', e.target.value)} />
          </label>
          <label className="inline-field">Kind
            <select className="input" value={form.actorKind} onChange={(e) => set('actorKind', e.target.value)}>
              <option value="">Anyone</option>
              {(Object.keys(KINDS) as ActorKind[]).map((k) => <option key={k} value={k}>{KINDS[k].label}</option>)}
            </select>
          </label>
          <label className="inline-field">Action
            <select className="input" value={form.action} onChange={(e) => set('action', e.target.value)}>
              <option value="">All actions</option>
              {AUDIT_ACTION_PREFIXES.map((a) => <option key={a} value={a}>{a.replace(/\.$/, '').replace(/_/g, ' ')}</option>)}
            </select>
          </label>
          <label className="inline-field">About
            <select className="input" value={form.subjectType} onChange={(e) => set('subjectType', e.target.value)}>
              <option value="">Anything</option>
              {SUBJECT_TYPES.map((t) => <option key={t} value={t}>{t.replace(/_/g, ' ')}</option>)}
            </select>
          </label>
          <label className="inline-field">Id
            <input className="input mono" style={{ maxWidth: 140 }} value={form.subjectId} placeholder="Subject id" onChange={(e) => set('subjectId', e.target.value)} />
          </label>
          <label className="inline-field">From
            <input className="input" type="date" value={form.from} onChange={(e) => set('from', e.target.value)} />
          </label>
          <label className="inline-field">To
            <input className="input" type="date" value={form.to} onChange={(e) => set('to', e.target.value)} />
          </label>
          <label className="check-row" style={{ padding: 0, fontSize: 14 }}>
            <input type="checkbox" checked={form.supportOnly} onChange={(e) => set('supportOnly', e.target.checked)} />
            Support passes only
          </label>
          {filtered ? <Button size="sm" onClick={() => setForm({ actor: '', actorKind: '', action: '', subjectType: '', subjectId: '', supportOnly: false, from: '', to: '' })}>Clear filters</Button> : null}
        </div>
        {dateProblem ? <div style={{ padding: '12px 16px 0' }}><span className="field-error">{dateProblem}</span></div> : null}

        {first.status === 'error' ? (
          <div style={{ padding: 16 }}><Notice kind="error" action={<Button size="sm" onClick={reload}>Try again</Button>}>The audit log didn't load: {first.error.message}</Notice></div>
        ) : null}
        {first.status === 'loading' && entries.length === 0 ? <p className="muted" role="status" style={{ padding: 16, margin: 0 }}>Loading the audit log…</p> : null}
        {first.status === 'ready' && entries.length === 0 ? (
          <div className="empty"><strong>No entries match</strong><span>{filtered ? 'Try other filters.' : 'Changes appear here as people use the workspace.'}</span></div>
        ) : null}
        {entries.length > 0 ? (
          <div className="table-scroll">
            <table className="data" style={{ minWidth: 820 }}>
              <thead><tr><th>When</th><th>Who</th><th>Action</th><th>About</th><th>Details</th></tr></thead>
              <tbody>
                {entries.map((e) => (
                  <tr key={e.id}>
                    <td style={{ whiteSpace: 'nowrap' }}>{when.format(new Date(e.at))}</td>
                    <td>
                      {e.actorName}
                      {e.actorKind === 'support' || e.actorKind === 'platform' ? <> <StatusPill kind={KINDS[e.actorKind].kind}>{KINDS[e.actorKind].label}</StatusPill></> : null}
                      {e.supportPassId ? <div className="muted" style={{ fontSize: 12.5 }}>Under a support pass</div> : null}
                    </td>
                    <td className="mono" style={{ fontSize: 13 }}>{e.action}</td>
                    <td>
                      {e.targetType ? e.targetType.replace(/_/g, ' ') : <span className="muted">—</span>}
                      {e.targetType && e.targetId && LINKS[e.targetType] ? <div><Link to={LINKS[e.targetType]!(e.targetId)} className="mono" style={{ fontSize: 13 }}>Open</Link></div> : null}
                    </td>
                    <td>{e.details}</td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        ) : null}
        {moreError ? <div style={{ padding: '12px 16px 0' }}><Notice kind="error" action={<Button size="sm" onClick={() => void loadMore()}>Try again</Button>}>{moreError}</Notice></div> : null}
        {entries.length > 0 ? (
          <div className="pager">
            <span className="muted" role="status">{entries.length.toLocaleString('en-US')} entries shown{done ? ', the oldest included' : ''}</span>
            <Button size="sm" busy={loadingMore} disabledReason={done ? 'There are no older entries.' : null} onClick={() => void loadMore()}>{loadingMore ? 'Loading…' : 'Load more'}</Button>
          </div>
        ) : null}
      </section>
    </div>
  );
}
