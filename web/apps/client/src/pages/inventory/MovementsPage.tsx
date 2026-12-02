import { useState, type FormEvent } from 'react';
import { Link } from 'react-router';
import { ApiError } from '../../../../../shared/api/http';
import { errorText } from '../../../../../shared/errors';
import { useLoad } from '../../../../../shared/hooks';
import { Button, Dialog, Field, Notice } from '../../../../../shared/ui';
import { useAssetApis } from '../../api/context';
import { ALL_MOVEMENTS, ALL_PARTS, MOVEMENT_LABELS, formatMoney, formatQty, parseQty, type MovementKind, type StockChange } from '../../api/inventory';
import { ALL_WORK } from '../../api/workorders';
import { PERMISSIONS } from '../../api/access';
import { readReason, useMe } from '../../me';
import { DownloadButtons } from '../reports/ReportsPage';
import { ListStates, Pager, formatWhen, useFilters, useManageReason, useStores } from './common';

export type StockAction = 'receive' | 'issue' | 'return' | 'adjust' | 'transfer';
const ACTIONS: { action: StockAction; label: string }[] = [
  { action: 'receive', label: 'Receive' },
  { action: 'issue', label: 'Issue' },
  { action: 'return', label: 'Return' },
  { action: 'adjust', label: 'Adjust' },
  { action: 'transfer', label: 'Transfer' },
];

export function MovementsPage() {
  const { inventory, reports } = useAssetApis();
  const me = useMe();
  const f = useFilters<'store' | 'part' | 'kind'>();
  const { stores } = useStores();
  const [parts] = useLoad(() => inventory.parts({ ...ALL_PARTS, active: null, pageSize: 500 }), [inventory]);
  const query = { ...ALL_MOVEMENTS, storeId: f.get('store'), partId: f.get('part'), kind: f.get('kind') as MovementKind | null, page: f.page };
  const [page, reload] = useLoad(() => inventory.movements(query), [inventory, JSON.stringify(query)]);
  const [dialog, setDialog] = useState<StockAction | null>(null);
  const [message, setMessage] = useState<string | null>(null);
  const manageReason = useManageReason('move stock');
  const rows = page.data?.items ?? [];

  return (
    <div className="page">
      <div className="page-head">
        <div style={{ flexGrow: 1 }}>
          <div className="eyebrow">Inventory · Movements</div>
          <h1>Movements</h1>
          <p className="muted" style={{ margin: '4px 0 0' }}>Every change to stock, newest first. Nothing here can be edited; correct a mistake with another movement.</p>
        </div>
        <div className="row-actions" role="group" aria-label="Record a movement">
          {ACTIONS.map((a) => <Button key={a.action} variant={a.action === 'receive' ? 'primary' : undefined} disabledReason={manageReason} onClick={() => { setDialog(a.action); setMessage(null); }}>{a.label}</Button>)}
        </div>
      </div>
      {message ? <Notice kind="ok" action={<Button size="sm" onClick={() => setMessage(null)}>Dismiss</Button>}>{message}</Notice> : null}

      <section className="card" aria-label="Movements">
        <div className="toolbar">
          <label className="inline-field">Store
            <select className="input" value={query.storeId ?? ''} onChange={(e) => f.set({ store: e.target.value })}>
              <option value="">All stores</option>
              {stores.map((s) => <option key={s.id} value={s.id}>{s.name}</option>)}
            </select>
          </label>
          <label className="inline-field">Part
            <select className="input" value={query.partId ?? ''} onChange={(e) => f.set({ part: e.target.value })}>
              <option value="">All parts</option>
              {(parts.data?.items ?? []).map((p) => <option key={p.id} value={p.id}>{p.number} · {p.name}</option>)}
            </select>
          </label>
          <label className="inline-field">Kind
            <select className="input" value={query.kind ?? ''} onChange={(e) => f.set({ kind: e.target.value })}>
              <option value="">All kinds</option>
              {(Object.keys(MOVEMENT_LABELS) as MovementKind[]).map((k) => <option key={k} value={k}>{MOVEMENT_LABELS[k]}</option>)}
            </select>
          </label>
          <div style={{ marginLeft: 'auto' }}>
            <DownloadButtons what="these movements" label="Export" disabledReason={readReason(me, PERMISSIONS.viewReports, 'export movements')}
              run={(f) => reports.movementsFile({ storeId: query.storeId, partId: query.partId, kind: query.kind }, f)} />
          </div>
        </div>
        <ListStates state={page} count={rows.length} reload={reload} noun="movements"
          empty={<><strong>No movements match</strong><span>{query.storeId || query.partId || query.kind ? 'Try other filters.' : 'Receive your first delivery to start the ledger.'}</span></>} />
        {rows.length > 0 ? (
          <div className="table-scroll">
            <table className="data" style={{ minWidth: 900 }}>
              <thead><tr><th>When</th><th>What</th><th>Part</th><th>Store</th><th className="num">Change</th><th className="num">On hand after</th><th>Why</th><th>By</th></tr></thead>
              <tbody>
                {rows.map((m) => (
                  <tr key={m.id}>
                    <td style={{ whiteSpace: 'nowrap' }}>{formatWhen(m.at)}</td>
                    <td>{MOVEMENT_LABELS[m.kind]}</td>
                    <td><Link to={`/inventory/parts/${m.part.id}`} className="mono">{m.part.number}</Link><div className="muted" style={{ fontSize: 13 }}>{m.part.name}</div></td>
                    <td>{m.store.name}</td>
                    <td className={`num mono ${m.quantity < 0 ? 'qty-out' : 'qty-in'}`}>{m.quantity > 0 ? '+' : '−'}{formatQty(Math.abs(m.quantity), m.part.unit)}</td>
                    <td className="num mono">{formatQty(m.onHandAfter)}</td>
                    <td>
                      {m.reason || (m.workOrderNumber ? null : <span className="muted">—</span>)}
                      {m.workOrderId ? <div><Link to={`/work-orders/${m.workOrderId}`} className="mono">{m.workOrderNumber}</Link></div> : null}
                      {m.purchaseRequestId ? <div><Link to={`/inventory/purchases/${m.purchaseRequestId}`}>Purchase request</Link></div> : null}
                      {m.unitCost !== null ? <div className="muted" style={{ fontSize: 13 }}>{formatMoney(m.unitCost)} per {m.part.unit}</div> : null}
                    </td>
                    <td>{m.byName}</td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        ) : null}
        <Pager page={query.page} pageSize={query.pageSize} total={page.data?.total ?? 0} noun="movements" onPage={(n) => f.set({ page: String(n) })} />
      </section>

      {dialog ? (
        <MovementDialog action={dialog} partId={query.partId} storeId={query.storeId} onClose={() => setDialog(null)}
          onDone={(text) => { setDialog(null); setMessage(text); reload(); }} />
      ) : null}
    </div>
  );
}

const TITLES: Record<StockAction, string> = {
  receive: 'Receive parts',
  issue: 'Issue parts',
  return: 'Return parts to stock',
  adjust: 'Adjust stock',
  transfer: 'Transfer between stores',
};

type Errors = Partial<Record<'part' | 'store' | 'toStore' | 'quantity' | 'unitCost' | 'reason', string>>;

export function MovementDialog({ action, partId, storeId, onClose, onDone }: {
  action: StockAction; partId?: string | null; storeId?: string | null; onClose: () => void; onDone: (message: string) => void;
}) {
  const { inventory, workorders } = useAssetApis();
  const { stores } = useStores();
  const [parts] = useLoad(() => inventory.parts({ ...ALL_PARTS, active: action === 'receive' ? true : null, pageSize: 500 }), [inventory, action]);
  const [work] = useLoad(() => (action === 'issue' || action === 'return' ? workorders.list({ ...ALL_WORK, pageSize: 100 }) : Promise.resolve(null)), [workorders, action]);
  const [form, setForm] = useState({
    partId: partId ?? '', storeId: storeId ?? '', toStoreId: '', quantity: '', unitCost: '', note: '', workOrderId: '',
    mode: 'counted' as 'counted' | 'change', reason: '',
  });
  const [errors, setErrors] = useState<Errors>({});
  const [formError, setFormError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  const part = parts.data?.items.find((p) => p.id === form.partId);
  const unit = part?.unit ?? 'each';
  const [level] = useLoad(
    () => (form.partId && form.storeId ? inventory.stock({ storeId: form.storeId, partId: form.partId }).then((l) => l[0] ?? null) : Promise.resolve(null)),
    [inventory, form.partId, form.storeId],
  );
  const set = (k: keyof typeof form, v: string, clear?: keyof Errors) => { setForm({ ...form, [k]: v }); if (clear) setErrors({ ...errors, [clear]: undefined }); };
  const activeStores = stores.filter((s) => s.active);

  async function submit(e: FormEvent) {
    e.preventDefault();
    const found: Errors = {};
    if (!form.partId) found.part = 'Choose a part.';
    if (!form.storeId) found.store = action === 'transfer' ? 'Choose the store the parts leave.' : 'Choose a store.';
    if (action === 'transfer' && !form.toStoreId) found.toStore = 'Choose the store the parts go to.';
    else if (action === 'transfer' && form.toStoreId === form.storeId) found.toStore = 'Choose a different store to move the parts to.';
    const adjustChange = action === 'adjust' && form.mode === 'change';
    const qty = parseQty(form.quantity, unit, { allowNegative: adjustChange, allowZero: action === 'adjust' && form.mode === 'counted' });
    if (typeof qty === 'string') found.quantity = qty;
    let cost: number | null = null;
    if (action === 'receive' && form.unitCost.trim()) {
      cost = Number(form.unitCost);
      if (Number.isNaN(cost) || cost < 0) found.unitCost = 'Enter a cost of 0 or more, or leave it empty.';
    }
    if (action === 'adjust' && !form.reason.trim()) found.reason = 'Say why, e.g. "Stock count" or "Damaged".';
    setErrors(found);
    setFormError(null);
    if (Object.keys(found).length || typeof qty === 'string') return;
    setBusy(true);
    const note = form.note.trim() || null;
    const workOrderId = form.workOrderId || null;
    try {
      let result: StockChange;
      if (action === 'receive') result = await inventory.receive({ storeId: form.storeId, partId: form.partId, quantity: qty, unitCost: cost, note });
      else if (action === 'issue') result = await inventory.issue({ storeId: form.storeId, partId: form.partId, quantity: qty, workOrderId, note });
      else if (action === 'return') result = await inventory.returnParts({ storeId: form.storeId, partId: form.partId, quantity: qty, workOrderId, note });
      else if (action === 'adjust') result = await inventory.adjust({ storeId: form.storeId, partId: form.partId, countedQuantity: adjustChange ? null : qty, change: adjustChange ? qty : null, reason: form.reason.trim() });
      else result = await inventory.transfer({ fromStoreId: form.storeId, toStoreId: form.toStoreId, partId: form.partId, quantity: qty, note });
      onDone(result.levels.map((l) => `${l.store.name} now holds ${formatQty(l.onHand, l.part.unit)} of ${l.part.number}.`).join(' '));
    } catch (err) {
      if (err instanceof ApiError && Object.keys(err.fieldErrors).length) {
        setErrors({
          part: err.field('partId'), store: err.field('storeId') ?? err.field('fromStoreId'), toStore: err.field('toStoreId'),
          quantity: err.field('quantity') ?? err.field('countedQuantity') ?? err.field('change'), unitCost: err.field('unitCost'), reason: err.field('reason'),
        });
      } else setFormError(errorText(err, 'The movement could not be recorded.'));
      setBusy(false);
    }
  }

  const quantityLabel = action === 'adjust' ? (form.mode === 'counted' ? `Counted on the shelf (${unit})` : `Change (${unit}), e.g. -2 or 5`) : `Quantity (${unit})`;
  const levelNote = level.data
    ? `${level.data.store.name} holds ${formatQty(level.data.onHand, unit)}; ${formatQty(level.data.available, unit)} available${level.data.reserved ? `, ${formatQty(level.data.reserved, unit)} reserved for work` : ''}.`
    : form.partId && form.storeId && level.status === 'ready' ? 'This store holds none yet.' : undefined;

  return (
    <Dialog title={TITLES[action]} onClose={onClose}>
      <form onSubmit={submit} noValidate className="stack-form">
        {formError ? <Notice kind="error">{formError}</Notice> : null}
        <Field label="Part" required error={errors.part}>
          <select className="input" value={form.partId} onChange={(e) => set('partId', e.target.value, 'part')}>
            <option value="">{parts.status === 'loading' ? 'Loading parts…' : 'Choose a part'}</option>
            {(parts.data?.items ?? []).map((p) => <option key={p.id} value={p.id}>{p.number} · {p.name} ({p.unit})</option>)}
          </select>
        </Field>
        <div className="form-row">
          <Field label={action === 'transfer' ? 'From store' : 'Store'} required error={errors.store} hint={levelNote} style={{ flex: '1 1 200px' }}>
            <select className="input" value={form.storeId} onChange={(e) => set('storeId', e.target.value, 'store')}>
              <option value="">Choose a store</option>
              {activeStores.map((s) => <option key={s.id} value={s.id}>{s.name} · {s.siteName}</option>)}
            </select>
          </Field>
          {action === 'transfer' ? (
            <Field label="To store" required error={errors.toStore} style={{ flex: '1 1 200px' }}>
              <select className="input" value={form.toStoreId} onChange={(e) => set('toStoreId', e.target.value, 'toStore')}>
                <option value="">Choose a store</option>
                {activeStores.filter((s) => s.id !== form.storeId).map((s) => <option key={s.id} value={s.id}>{s.name} · {s.siteName}</option>)}
              </select>
            </Field>
          ) : null}
        </div>
        {action === 'adjust' ? (
          <fieldset className="check-group">
            <legend>How</legend>
            <label className="check-row" style={{ padding: 0 }}>
              <input type="radio" name="adjust-mode" checked={form.mode === 'counted'} onChange={() => set('mode', 'counted', 'quantity')} /> I counted what's on the shelf
            </label>
            <label className="check-row" style={{ padding: 0 }}>
              <input type="radio" name="adjust-mode" checked={form.mode === 'change'} onChange={() => set('mode', 'change', 'quantity')} /> Change by an amount
            </label>
          </fieldset>
        ) : null}
        <div className="form-row">
          <Field label={quantityLabel} required error={errors.quantity} hint={unit === 'each' ? 'Whole numbers only.' : 'Up to 3 decimal places.'} style={{ flex: '1 1 160px' }}>
            <input className="input mono" inputMode="decimal" value={form.quantity} onChange={(e) => set('quantity', e.target.value, 'quantity')} />
          </Field>
          {action === 'receive' ? (
            <Field label="Unit cost" error={errors.unitCost} hint={part ? `Usually ${formatMoney(part.unitCost)}.` : undefined} style={{ flex: '1 1 140px' }}>
              <input className="input mono" inputMode="decimal" value={form.unitCost} onChange={(e) => set('unitCost', e.target.value, 'unitCost')} />
            </Field>
          ) : null}
        </div>
        {action === 'issue' || action === 'return' ? (
          <Field label="Work order" hint="Optional. Parts planned on a work order are issued from its Parts card.">
            <select className="input" value={form.workOrderId} onChange={(e) => set('workOrderId', e.target.value)}>
              <option value="">None</option>
              {(work.data?.items ?? []).map((w) => <option key={w.id} value={w.id}>{w.number} · {w.title}</option>)}
            </select>
          </Field>
        ) : null}
        {action === 'adjust' ? (
          <Field label="Reason" required error={errors.reason}>
            <input className="input" value={form.reason} onChange={(e) => set('reason', e.target.value, 'reason')} placeholder="e.g. Stock count" />
          </Field>
        ) : (
          <Field label="Note">
            <input className="input" value={form.note} onChange={(e) => set('note', e.target.value)} placeholder={action === 'receive' ? 'e.g. Delivery note 4471' : undefined} />
          </Field>
        )}
        <div className="dialog-actions">
          <Button onClick={onClose}>Cancel</Button>
          <Button type="submit" variant="primary" busy={busy}>{busy ? 'Saving…' : TITLES[action].split(' ')[0]}</Button>
        </div>
      </form>
    </Dialog>
  );
}
