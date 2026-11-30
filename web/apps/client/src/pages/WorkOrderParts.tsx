import { useState, type FormEvent } from 'react';
import { Link } from 'react-router';
import { ApiError } from '../../../../shared/api/http';
import { errorText } from '../../../../shared/errors';
import { useLoad } from '../../../../shared/hooks';
import { Button, Dialog, Field, Notice, PlusIcon, StatusPill } from '../../../../shared/ui';
import { useAssetApis } from '../api/context';
import { ALL_PARTS, LINE_STATE, formatQty, parseQty, type PartLine, type WorkOrderParts } from '../api/inventory';
import { readOnlyReason, useMe } from '../me';

/** The Parts card on a work order: plan parts from a store (reserving them), record what was used (issuing it), remove planned lines. */
export function WorkOrderPartsCard({ workOrderId, siteId }: { workOrderId: string; siteId: string | null }) {
  const { inventory } = useAssetApis();
  const me = useMe();
  const [loaded, reload] = useLoad(() => inventory.workOrderParts(workOrderId), [inventory, workOrderId]);
  const [current, setCurrent] = useState<WorkOrderParts | null>(null);
  const [planning, setPlanning] = useState(false);
  const [using, setUsing] = useState<PartLine | null>(null);
  const [busy, setBusy] = useState<string | null>(null);
  const [message, setMessage] = useState<{ kind: 'ok' | 'error'; text: string } | null>(null);
  const data = current?.workOrderId === workOrderId ? current : loaded.data;
  const readOnly = readOnlyReason(me);
  const lines = data?.lines ?? [];

  const update = (next: WorkOrderParts, text: string) => {
    setCurrent(next);
    setMessage({ kind: 'ok', text });
  };
  const remove = async (line: PartLine) => {
    setBusy(line.id);
    setMessage(null);
    try {
      update(await inventory.removePartLine(workOrderId, line.id), `${line.part.number} was removed; its reservation is released.`);
    } catch (err) {
      setMessage({ kind: 'error', text: errorText(err, 'The line could not be removed.') });
    } finally {
      setBusy(null);
    }
  };

  return (
    <section className="card" aria-labelledby="wo-parts">
      <div className="toolbar">
        <h2 id="wo-parts" className="card-title" style={{ flexGrow: 1 }}>Parts</h2>
        <Button size="sm" disabledReason={readOnly ?? data?.cannotPlanReason ?? (data ? null : 'Parts are still loading.')} onClick={() => { setPlanning(true); setMessage(null); }}>
          <PlusIcon /> Plan a part
        </Button>
      </div>
      {message ? <div style={{ padding: '12px 16px 0' }}><Notice kind={message.kind} action={<Button size="sm" onClick={() => setMessage(null)}>Dismiss</Button>}>{message.text}</Notice></div> : null}
      {loaded.status === 'error' && !data ? (
        <div style={{ padding: 16 }}><Notice kind="error" action={<Button size="sm" onClick={reload}>Try again</Button>}>Parts didn't load: {loaded.error.message}</Notice></div>
      ) : null}
      {!data && loaded.status === 'loading' ? <p className="muted" role="status" style={{ padding: 16, margin: 0 }}>Loading parts…</p> : null}
      {data && lines.length === 0 ? (
        <div className="empty"><strong>No parts planned</strong><span>Plan the parts this job needs, and they're kept aside in the store.</span></div>
      ) : null}
      {lines.length > 0 ? (
        <div className="table-scroll">
          <table className="data" style={{ minWidth: 620 }}>
            <thead><tr><th>Part</th><th>Store</th><th className="num">Planned</th><th className="num">Used</th><th>State</th><th style={{ textAlign: 'right' }}>Actions</th></tr></thead>
            <tbody>
              {lines.map((l) => {
                const reason = readOnly ?? l.cannotChangeReason;
                return (
                  <tr key={l.id}>
                    <td><Link to={`/inventory/parts/${l.part.id}`} className="mono">{l.part.number}</Link><div>{l.part.name}</div></td>
                    <td>{l.store.name}</td>
                    <td className="num mono">{formatQty(l.planned, l.part.unit)}</td>
                    <td className="num mono">{l.used === null ? '–' : formatQty(l.used, l.part.unit)}</td>
                    <td><StatusPill kind={LINE_STATE[l.state].kind}>{LINE_STATE[l.state].label}</StatusPill></td>
                    <td>
                      <div className="row-actions">
                        <Button size="sm" disabledReason={reason} aria-label={`Record use of ${l.part.number}`} onClick={() => { setUsing(l); setMessage(null); }}>Record use</Button>
                        <Button size="sm" busy={busy === l.id} disabledReason={reason} aria-label={`Remove ${l.part.number}`} onClick={() => void remove(l)}>Remove</Button>
                      </div>
                    </td>
                  </tr>
                );
              })}
            </tbody>
          </table>
        </div>
      ) : null}
      {data ? <p className="muted foot-note">Planned parts are reserved in their store. Recording use issues them; recording 0 releases the reservation.</p> : null}

      {planning ? (
        <PlanDialog workOrderId={workOrderId} siteId={siteId} onClose={() => setPlanning(false)}
          onDone={(next, text) => { setPlanning(false); update(next, text); }} />
      ) : null}
      {using ? (
        <UseDialog workOrderId={workOrderId} line={using} onClose={() => setUsing(null)}
          onDone={(next, text) => { setUsing(null); update(next, text); }} />
      ) : null}
    </section>
  );
}

function PlanDialog({ workOrderId, siteId, onClose, onDone }: { workOrderId: string; siteId: string | null; onClose: () => void; onDone: (p: WorkOrderParts, text: string) => void }) {
  const { inventory } = useAssetApis();
  const [parts] = useLoad(() => inventory.parts({ ...ALL_PARTS, pageSize: 500 }), [inventory]);
  const [partId, setPartId] = useState('');
  const [stock] = useLoad(() => (partId ? inventory.stock({ partId }) : Promise.resolve([])), [inventory, partId]);
  const [storeId, setStoreId] = useState('');
  const [quantity, setQuantity] = useState('');
  const [errors, setErrors] = useState<{ part?: string; store?: string; quantity?: string }>({});
  const [formError, setFormError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  const part = parts.data?.items.find((p) => p.id === partId);
  // Stores at the work order's site first, then the rest.
  const levels = [...(stock.data ?? [])].sort((a, b) => Number(b.store.siteId === siteId) - Number(a.store.siteId === siteId) || b.available - a.available);

  async function submit(e: FormEvent) {
    e.preventDefault();
    const q = parseQty(quantity, part?.unit ?? 'each');
    const found = { part: partId ? undefined : 'Choose a part.', store: storeId ? undefined : 'Choose the store to take it from.', quantity: typeof q === 'string' ? q : undefined };
    setErrors(found);
    setFormError(null);
    if (found.part || found.store || typeof q === 'string') return;
    setBusy(true);
    try {
      onDone(await inventory.planPart(workOrderId, { partId, storeId, quantity: q }), `${formatQty(q, part!.unit)} of ${part!.number} is planned and kept aside.`);
    } catch (err) {
      if (err instanceof ApiError && Object.keys(err.fieldErrors).length) setErrors({ part: err.field('partId'), store: err.field('storeId'), quantity: err.field('quantity') });
      else setFormError(errorText(err, 'The part could not be planned.'));
      setBusy(false);
    }
  }

  return (
    <Dialog title="Plan a part" onClose={onClose}>
      <form onSubmit={submit} noValidate className="stack-form">
        {formError ? <Notice kind="error">{formError}</Notice> : null}
        <Field label="Part" required error={errors.part}>
          <select className="input" value={partId} onChange={(e) => { setPartId(e.target.value); setStoreId(''); setErrors({ ...errors, part: undefined }); }}>
            <option value="">{parts.status === 'loading' ? 'Loading parts…' : 'Choose a part'}</option>
            {(parts.data?.items ?? []).map((p) => <option key={p.id} value={p.id}>{p.number} · {p.name}</option>)}
          </select>
        </Field>
        <Field label="From store" required error={errors.store}
          hint={partId && stock.status === 'ready' && levels.length === 0 ? 'No store holds this part yet. Receive it first.' : undefined}>
          <select className="input" value={storeId} disabled={!partId} onChange={(e) => { setStoreId(e.target.value); setErrors({ ...errors, store: undefined }); }}>
            <option value="">{partId ? (stock.status === 'loading' ? 'Loading stores…' : 'Choose a store') : 'Choose a part first'}</option>
            {levels.map((l) => <option key={l.store.id} value={l.store.id}>{l.store.name} · {formatQty(l.available, l.part.unit)} available</option>)}
          </select>
        </Field>
        <Field label={`Quantity${part ? ` (${part.unit})` : ''}`} required error={errors.quantity} hint={part?.unit === 'each' ? 'Whole numbers only.' : 'Up to 3 decimal places.'}>
          <input className="input mono" inputMode="decimal" value={quantity} onChange={(e) => { setQuantity(e.target.value); setErrors({ ...errors, quantity: undefined }); }} />
        </Field>
        <div className="dialog-actions">
          <Button onClick={onClose}>Cancel</Button>
          <Button type="submit" variant="primary" busy={busy}>{busy ? 'Planning…' : 'Plan part'}</Button>
        </div>
      </form>
    </Dialog>
  );
}

function UseDialog({ workOrderId, line, onClose, onDone }: { workOrderId: string; line: PartLine; onClose: () => void; onDone: (p: WorkOrderParts, text: string) => void }) {
  const { inventory } = useAssetApis();
  const [used, setUsed] = useState(String(line.planned));
  const [error, setError] = useState<string | undefined>();
  const [formError, setFormError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);

  async function submit(e: FormEvent) {
    e.preventDefault();
    const q = parseQty(used, line.part.unit, { allowZero: true });
    if (typeof q === 'string') return setError(q);
    setBusy(true);
    setFormError(null);
    try {
      const next = await inventory.updatePartLine(workOrderId, line.id, { quantity: null, usedQuantity: q });
      onDone(next, q === 0 ? `None of ${line.part.number} was used; the reservation is released.` : `${formatQty(q, line.part.unit)} of ${line.part.number} is issued from ${line.store.name}.`);
    } catch (err) {
      if (err instanceof ApiError && err.field('usedQuantity')) setError(err.field('usedQuantity'));
      else setFormError(errorText(err, 'The use could not be recorded.'));
      setBusy(false);
    }
  }

  return (
    <Dialog title={`Record use of ${line.part.number}`} onClose={onClose}>
      <form onSubmit={submit} noValidate className="stack-form">
        {formError ? <Notice kind="error">{formError}</Notice> : null}
        <p style={{ margin: 0 }}>{formatQty(line.planned, line.part.unit)} planned from {line.store.name}.</p>
        <Field label={`Used (${line.part.unit})`} required error={error} hint="Enter 0 if none was used.">
          <input className="input mono" inputMode="decimal" value={used} onChange={(e) => { setUsed(e.target.value); setError(undefined); }} />
        </Field>
        <div className="dialog-actions">
          <Button onClick={onClose}>Cancel</Button>
          <Button type="submit" variant="primary" busy={busy}>{busy ? 'Saving…' : 'Record use'}</Button>
        </div>
      </form>
    </Dialog>
  );
}
