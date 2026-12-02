import { useState, type FormEvent } from 'react';
import { Link, useNavigate, useParams } from 'react-router';
import { ApiError } from '../../../../../shared/api/http';
import { errorText } from '../../../../../shared/errors';
import { useLoad } from '../../../../../shared/hooks';
import { Button, Dialog, Field, Notice, PlusIcon, StatusPill } from '../../../../../shared/ui';
import { useAssetApis } from '../../api/context';
import {
  ALL_PARTS, PURCHASE_ACTION_LABELS, PURCHASE_STATUS, formatMoney, formatQty, parseQty,
  type PurchaseAction, type PurchaseRequest, type PurchaseStatus,
} from '../../api/inventory';
import { readOnlyReason, useMe } from '../../me';
import { ListStates, Pager, formatWhen, useFilters, useManageReason, useStores } from './common';

export function PurchasesPage() {
  const { inventory } = useAssetApis();
  const navigate = useNavigate();
  const f = useFilters<'status' | 'store'>();
  const { stores } = useStores();
  const query = { status: f.get('status') as PurchaseStatus | null, storeId: f.get('store'), page: f.page, pageSize: 25 };
  const [page, reload] = useLoad(() => inventory.purchases(query), [inventory, JSON.stringify(query)]);
  const [creating, setCreating] = useState(false);
  const manageReason = useManageReason('raise purchase requests');
  const rows = page.data?.items ?? [];

  return (
    <div className="page">
      <div className="page-head">
        <div style={{ flexGrow: 1 }}>
          <div className="eyebrow">Inventory · Purchase requests</div>
          <h1>Purchase requests</h1>
          <p className="muted" style={{ margin: '4px 0 0' }}>Ask for parts to be bought. A draft is submitted, approved or rejected, then received into its store.</p>
        </div>
        <Button variant="primary" disabledReason={manageReason} onClick={() => setCreating(true)}><PlusIcon /> New request</Button>
      </div>

      <section className="card" aria-label="Purchase requests">
        <div className="toolbar">
          <label className="inline-field">Status
            <select className="input" value={query.status ?? ''} onChange={(e) => f.set({ status: e.target.value })}>
              <option value="">All statuses</option>
              {(Object.keys(PURCHASE_STATUS) as PurchaseStatus[]).map((s) => <option key={s} value={s}>{PURCHASE_STATUS[s].label}</option>)}
            </select>
          </label>
          <label className="inline-field">Store
            <select className="input" value={query.storeId ?? ''} onChange={(e) => f.set({ store: e.target.value })}>
              <option value="">All stores</option>
              {stores.map((s) => <option key={s.id} value={s.id}>{s.name}</option>)}
            </select>
          </label>
        </div>
        <ListStates state={page} count={rows.length} reload={reload} noun="purchase requests"
          empty={<><strong>No purchase requests match</strong><span>{query.status || query.storeId ? 'Try other filters.' : 'Raise one when stock runs low.'}</span></>} />
        {rows.length > 0 ? (
          <div className="table-scroll">
            <table className="data" style={{ minWidth: 720 }}>
              <thead><tr><th>Request</th><th>Status</th><th>Store</th><th>Parts</th><th className="num">Total</th><th>Requested by</th></tr></thead>
              <tbody>
                {rows.map((r) => (
                  <tr key={r.id}>
                    <td><Link to={`/inventory/purchases/${r.id}`} className="mono">{r.number}</Link><div className="muted" style={{ fontSize: 13 }}>{formatWhen(r.createdAt)}</div></td>
                    <td><StatusPill kind={PURCHASE_STATUS[r.status].kind}>{PURCHASE_STATUS[r.status].label}</StatusPill></td>
                    <td>{r.store.name}</td>
                    <td>{r.lines.map((l) => `${formatQty(l.quantity, l.part.unit)} ${l.part.number}`).join(', ')}</td>
                    <td className="num mono">{formatMoney(r.total)}</td>
                    <td>{r.requestedByName}</td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        ) : null}
        <Pager page={query.page} pageSize={query.pageSize} total={page.data?.total ?? 0} noun="requests" onPage={(n) => f.set({ page: String(n) })} />
      </section>
      {creating ? <PurchaseDialog request={null} onClose={() => setCreating(false)} onSaved={(r) => navigate(`/inventory/purchases/${r.id}`)} /> : null}
    </div>
  );
}

export function PurchaseDetailPage() {
  const { id = '' } = useParams();
  const { inventory } = useAssetApis();
  const me = useMe();
  const [req, reload] = useLoad(() => inventory.purchase(id), [inventory, id]);
  const [current, setCurrent] = useState<PurchaseRequest | null>(null);
  const [editing, setEditing] = useState(false);
  const [rejecting, setRejecting] = useState(false);
  const [busy, setBusy] = useState<string | null>(null);
  const [message, setMessage] = useState<{ kind: 'ok' | 'error'; text: string } | null>(null);
  const r = current?.id === id ? current : req.data;

  if (req.status === 'error' && !r) {
    return <div className="page"><Notice kind="error" action={<Button size="sm" onClick={reload}>Try again</Button>}>The purchase request didn't load: {req.error.message}</Notice></div>;
  }
  if (!r) return <div className="page"><p className="muted" role="status">Loading the purchase request…</p></div>;

  const reasonFor = (action: PurchaseAction) => readOnlyReason(me) ?? r.actions.find((a) => a.action === action)?.cannotReason ?? null;
  const act = async (action: 'submit' | 'approve' | 'receive') => {
    setBusy(action);
    setMessage(null);
    try {
      const next = await inventory.actOnPurchase(r.id, action);
      setCurrent(next);
      setMessage({ kind: 'ok', text: action === 'receive' ? `${next.number} is received; the parts are in ${next.store.name}.` : `${next.number} is ${PURCHASE_STATUS[next.status].label.toLowerCase()}.` });
    } catch (err) {
      setMessage({ kind: 'error', text: errorText(err, 'That did not work.') });
    } finally {
      setBusy(null);
    }
  };
  const editReason = readOnlyReason(me) ?? r.cannotEditReason;
  const s = PURCHASE_STATUS[r.status];

  return (
    <div className="page">
      <div className="page-head">
        <div style={{ flexGrow: 1 }}>
          <div className="eyebrow"><Link to="/inventory/purchases">Purchase requests</Link> · <span className="mono">{r.number}</span></div>
          <h1><span className="mono">{r.number}</span> <StatusPill kind={s.kind}>{s.label}</StatusPill></h1>
          <p className="muted" style={{ margin: '4px 0 0' }}>For {r.store.name} · requested by {r.requestedByName} on {formatWhen(r.createdAt)}</p>
        </div>
      </div>
      {message ? <Notice kind={message.kind} action={<Button size="sm" onClick={() => setMessage(null)}>Dismiss</Button>}>{message.text}</Notice> : null}
      {r.status === 'rejected' && r.rejectReason ? <Notice kind="warn">Rejected by {r.decidedByName ?? 'an approver'}: {r.rejectReason}</Notice> : null}

      <div className="action-bar" role="group" aria-label="Actions">
        <Button disabledReason={editReason} onClick={() => setEditing(true)}>Edit</Button>
        {(['submit', 'approve', 'receive'] as const).filter((a) => r.actions.some((x) => x.action === a)).map((a) => (
          <Button key={a} variant={reasonFor(a) ? undefined : 'primary'} busy={busy === a} disabledReason={reasonFor(a)} onClick={() => void act(a)}>{PURCHASE_ACTION_LABELS[a]}</Button>
        ))}
        {r.actions.some((x) => x.action === 'reject') ? <Button disabledReason={reasonFor('reject')} onClick={() => setRejecting(true)}>{PURCHASE_ACTION_LABELS.reject}</Button> : null}
      </div>

      <section className="card" aria-label="Lines">
        <div className="toolbar"><h2 className="card-title">Parts</h2></div>
        <div className="table-scroll">
          <table className="data" style={{ minWidth: 520 }}>
            <thead><tr><th>Part</th><th className="num">Quantity</th><th className="num">Unit cost</th><th className="num">Total</th></tr></thead>
            <tbody>
              {r.lines.map((l) => (
                <tr key={l.part.id}>
                  <td><Link to={`/inventory/parts/${l.part.id}`} className="mono">{l.part.number}</Link> {l.part.name}</td>
                  <td className="num mono">{formatQty(l.quantity, l.part.unit)}</td>
                  <td className="num mono">{formatMoney(l.unitCost)}</td>
                  <td className="num mono">{formatMoney(l.total)}</td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
        <div className="line-total"><span>Total</span><span className="mono">{formatMoney(r.total)}</span></div>
        {r.note ? <p className="foot-note">{r.note}</p> : null}
      </section>

      <section className="card" aria-label="History">
        <div className="toolbar"><h2 className="card-title">History</h2></div>
        <dl className="kv-list">
          <div className="kv"><dt>Created</dt><dd>{formatWhen(r.createdAt)}</dd></div>
          {r.submittedAt ? <div className="kv"><dt>Submitted</dt><dd>{formatWhen(r.submittedAt)}</dd></div> : null}
          {r.decidedAt ? <div className="kv"><dt>{r.status === 'rejected' ? 'Rejected' : 'Approved'}</dt><dd>{formatWhen(r.decidedAt)}{r.decidedByName ? ` by ${r.decidedByName}` : ''}</dd></div> : null}
          {r.receivedAt ? <div className="kv"><dt>Received</dt><dd>{formatWhen(r.receivedAt)}</dd></div> : null}
        </dl>
      </section>

      {editing ? <PurchaseDialog request={r} onClose={() => setEditing(false)} onSaved={(next) => { setEditing(false); setCurrent(next); setMessage({ kind: 'ok', text: `${next.number} is saved.` }); }} /> : null}
      {rejecting ? <RejectDialog request={r} onClose={() => setRejecting(false)} onDone={(next) => { setRejecting(false); setCurrent(next); setMessage({ kind: 'ok', text: `${next.number} is rejected.` }); }} /> : null}
    </div>
  );
}

function RejectDialog({ request, onClose, onDone }: { request: PurchaseRequest; onClose: () => void; onDone: (r: PurchaseRequest) => void }) {
  const { inventory } = useAssetApis();
  const [reason, setReason] = useState('');
  const [error, setError] = useState<string | undefined>();
  const [formError, setFormError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  async function submit(e: FormEvent) {
    e.preventDefault();
    if (!reason.trim()) return setError('Say why, so the requester can fix it.');
    setBusy(true);
    setFormError(null);
    try {
      onDone(await inventory.rejectPurchase(request.id, reason.trim()));
    } catch (err) {
      if (err instanceof ApiError && err.field('reason')) setError(err.field('reason'));
      else setFormError(errorText(err, 'The request could not be rejected.'));
      setBusy(false);
    }
  }
  return (
    <Dialog title={`Reject ${request.number}`} onClose={onClose}>
      <form onSubmit={submit} noValidate className="stack-form">
        {formError ? <Notice kind="error">{formError}</Notice> : null}
        <Field label="Reason" required error={error} hint="The requester sees this.">
          <textarea className="input" rows={3} value={reason} onChange={(e) => { setReason(e.target.value); setError(undefined); }} />
        </Field>
        <div className="dialog-actions">
          <Button onClick={onClose}>Cancel</Button>
          <Button type="submit" variant="danger" busy={busy}>{busy ? 'Rejecting…' : 'Reject request'}</Button>
        </div>
      </form>
    </Dialog>
  );
}

interface LineDraft { key: number; partId: string; quantity: string; unitCost: string }

function PurchaseDialog({ request, onClose, onSaved }: { request: PurchaseRequest | null; onClose: () => void; onSaved: (r: PurchaseRequest) => void }) {
  const { inventory } = useAssetApis();
  const { stores } = useStores();
  const [parts] = useLoad(() => inventory.parts({ ...ALL_PARTS, pageSize: 500 }), [inventory]);
  const [storeId, setStoreId] = useState(request?.store.id ?? '');
  const [note, setNote] = useState(request?.note ?? '');
  const [lines, setLines] = useState<LineDraft[]>(
    request ? request.lines.map((l, i) => ({ key: i, partId: l.part.id, quantity: String(l.quantity), unitCost: String(l.unitCost) })) : [{ key: 0, partId: '', quantity: '', unitCost: '' }],
  );
  const [errors, setErrors] = useState<Record<string, string | undefined>>({});
  const [formError, setFormError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  const partOf = (id: string) => parts.data?.items.find((p) => p.id === id);
  const setLine = (key: number, change: Partial<LineDraft>) => {
    setLines(lines.map((l) => (l.key === key ? { ...l, ...change } : l)));
    setErrors({ ...errors, [`q${key}`]: undefined, [`p${key}`]: undefined, [`c${key}`]: undefined, lines: undefined });
  };

  async function submit(e: FormEvent) {
    e.preventDefault();
    const found: Record<string, string> = {};
    if (!storeId) found.store = 'Choose the store the parts go to.';
    if (!lines.length) found.lines = 'Add at least one part.';
    const body = lines.map((l) => {
      const p = partOf(l.partId);
      if (!p) found[`p${l.key}`] = 'Choose a part.';
      const q = parseQty(l.quantity, p?.unit ?? 'each');
      if (typeof q === 'string') found[`q${l.key}`] = q;
      const c = l.unitCost.trim() === '' ? (p?.unitCost ?? 0) : Number(l.unitCost);
      if (Number.isNaN(c) || c < 0) found[`c${l.key}`] = 'Enter a cost of 0 or more.';
      return { partId: l.partId, quantity: typeof q === 'number' ? q : 0, unitCost: c };
    });
    if (new Set(lines.map((l) => l.partId)).size < lines.length) found.lines = 'Each part can appear once. Change the quantity instead.';
    setErrors(found);
    setFormError(null);
    if (Object.keys(found).length) return;
    setBusy(true);
    try {
      const input = { storeId, lines: body, note: note.trim() };
      onSaved(request ? await inventory.updatePurchase(request.id, input) : await inventory.createPurchase(input));
    } catch (err) {
      if (err instanceof ApiError && Object.keys(err.fieldErrors).length) setErrors({ store: err.field('storeId'), lines: err.field('lines') });
      else setFormError(errorText(err, 'The request could not be saved.'));
      setBusy(false);
    }
  }

  const total = lines.reduce((n, l) => {
    const q = Number(l.quantity);
    const c = l.unitCost.trim() === '' ? (partOf(l.partId)?.unitCost ?? 0) : Number(l.unitCost);
    return Number.isFinite(q * c) ? n + q * c : n;
  }, 0);

  return (
    <Dialog title={request ? `Edit ${request.number}` : 'New purchase request'} onClose={onClose}>
      <form onSubmit={submit} noValidate className="stack-form">
        {formError ? <Notice kind="error">{formError}</Notice> : null}
        <Field label="For store" required error={errors.store}>
          <select className="input" value={storeId} onChange={(e) => { setStoreId(e.target.value); setErrors({ ...errors, store: undefined }); }}>
            <option value="">Choose a store</option>
            {stores.filter((s) => s.active).map((s) => <option key={s.id} value={s.id}>{s.name} · {s.siteName}</option>)}
          </select>
        </Field>
        <fieldset className="check-group">
          <legend>Parts</legend>
          {errors.lines ? <span className="field-error">{errors.lines}</span> : null}
          {lines.map((l, i) => {
            const p = partOf(l.partId);
            return (
              <div key={l.key} className="form-row" style={{ alignItems: 'flex-end' }}>
                <Field label={`Part ${i + 1}`} error={errors[`p${l.key}`]} style={{ flex: '3 1 200px' }}>
                  <select className="input" value={l.partId} onChange={(e) => setLine(l.key, { partId: e.target.value })}>
                    <option value="">Choose a part</option>
                    {(parts.data?.items ?? []).map((x) => <option key={x.id} value={x.id}>{x.number} · {x.name}</option>)}
                  </select>
                </Field>
                <Field label={`Quantity${p ? ` (${p.unit})` : ''}`} error={errors[`q${l.key}`]} style={{ flex: '1 1 90px' }}>
                  <input className="input mono" inputMode="decimal" value={l.quantity} onChange={(e) => setLine(l.key, { quantity: e.target.value })} />
                </Field>
                <Field label="Unit cost" error={errors[`c${l.key}`]} style={{ flex: '1 1 90px' }}>
                  <input className="input mono" inputMode="decimal" value={l.unitCost} placeholder={p ? String(p.unitCost) : ''} onChange={(e) => setLine(l.key, { unitCost: e.target.value })} />
                </Field>
                <Button size="sm" aria-label={`Remove part ${i + 1}`} disabledReason={lines.length === 1 ? 'A request needs at least one part.' : null}
                  onClick={() => setLines(lines.filter((x) => x.key !== l.key))}>Remove</Button>
              </div>
            );
          })}
          <div><Button size="sm" onClick={() => setLines([...lines, { key: Math.max(0, ...lines.map((x) => x.key)) + 1, partId: '', quantity: '', unitCost: '' }])}><PlusIcon /> Add a part</Button></div>
        </fieldset>
        <div className="line-total" style={{ padding: '4px 0' }}><span>Total</span><span className="mono">{formatMoney(total)}</span></div>
        <Field label="Note">
          <textarea className="input" rows={2} value={note} onChange={(e) => setNote(e.target.value)} />
        </Field>
        <div className="dialog-actions">
          <Button onClick={onClose}>Cancel</Button>
          <Button type="submit" variant="primary" busy={busy}>{busy ? 'Saving…' : request ? 'Save request' : 'Save draft'}</Button>
        </div>
      </form>
    </Dialog>
  );
}
