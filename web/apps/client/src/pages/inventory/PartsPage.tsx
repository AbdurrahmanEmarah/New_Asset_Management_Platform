import { useState, type FormEvent } from 'react';
import { Link, useNavigate, useParams } from 'react-router';
import { ApiError } from '../../../../../shared/api/http';
import { errorText } from '../../../../../shared/errors';
import { useDebounced, useLoad } from '../../../../../shared/hooks';
import { Button, Dialog, Field, Notice, PlusIcon, StatusPill } from '../../../../../shared/ui';
import { useAssetApis } from '../../api/context';
import { ALL_MOVEMENTS, ALL_PARTS, MOVEMENT_LABELS, formatMoney, formatQty, type Part, type PartInput } from '../../api/inventory';
import { ListStates, Pager, formatWhen, useFilters, useManageReason } from './common';

const UNITS = ['each', 'kg', 'g', 'litre', 'ml', 'm', 'box', 'pack'];

export function PartsPage() {
  const { inventory, catalog } = useAssetApis();
  const navigate = useNavigate();
  const f = useFilters<'q' | 'category' | 'type' | 'show'>();
  const [search, setSearch] = useState(f.get('q') ?? '');
  const debounced = useDebounced(search);
  const show = f.get('show') ?? 'active';
  const query = { ...ALL_PARTS, search: debounced, category: f.get('category'), assetTypeId: f.get('type'), active: show === 'all' ? null : show === 'active', page: f.page };
  const [page, reload] = useLoad(() => inventory.parts(query), [inventory, JSON.stringify(query)]);
  const [types] = useLoad(() => catalog.types(false), [catalog]);
  const [categories] = useLoad(async () => [...new Set((await inventory.parts({ ...ALL_PARTS, active: null, pageSize: 500 })).items.map((p) => p.category).filter(Boolean))].sort(), [inventory]);
  const [creating, setCreating] = useState(false);
  const manageReason = useManageReason('add parts');
  const rows = page.data?.items ?? [];
  const typeName = (id: string) => types.data?.find((t) => t.id === id)?.name ?? 'Unknown type';

  return (
    <div className="page">
      <div className="page-head">
        <div style={{ flexGrow: 1 }}>
          <div className="eyebrow">Inventory · Parts</div>
          <h1>Parts</h1>
          <p className="muted" style={{ margin: '4px 0 0' }}>The spare parts and consumables you keep. Quantities are totals over the stores you can see.</p>
        </div>
        <Button variant="primary" disabledReason={manageReason} onClick={() => setCreating(true)}><PlusIcon /> New part</Button>
      </div>

      <section className="card" aria-label="Parts">
        <div className="toolbar register-filters">
          <label className="visually-hidden" htmlFor="part-search">Search by number or name</label>
          <input id="part-search" className="input" style={{ maxWidth: 260 }} placeholder="Search by number or name" value={search}
            onChange={(e) => { setSearch(e.target.value); f.set({ q: e.target.value }); }} />
          <label className="inline-field">Category
            <select className="input" value={f.get('category') ?? ''} onChange={(e) => f.set({ category: e.target.value })}>
              <option value="">All categories</option>
              {(categories.data ?? []).map((c) => <option key={c} value={c}>{c}</option>)}
            </select>
          </label>
          <label className="inline-field">Fits
            <select className="input" value={f.get('type') ?? ''} onChange={(e) => f.set({ type: e.target.value })}>
              <option value="">Any asset type</option>
              {(types.data ?? []).map((t) => <option key={t.id} value={t.id}>{t.name}</option>)}
            </select>
          </label>
          <label className="inline-field">Show
            <select className="input" value={show} onChange={(e) => f.set({ show: e.target.value === 'active' ? null : e.target.value })}>
              <option value="active">In use</option>
              <option value="archived">Archived</option>
              <option value="all">All parts</option>
            </select>
          </label>
        </div>
        <ListStates state={page} count={rows.length} reload={reload} noun="parts"
          empty={<><strong>No parts match</strong><span>{query.search || query.category || query.assetTypeId ? 'Try other filters.' : 'Add the parts you keep in stock.'}</span></>} />
        {rows.length > 0 ? (
          <div className="table-scroll">
            <table className="data" style={{ minWidth: 760 }}>
              <thead><tr><th>Part</th><th>Category</th><th>Fits</th><th className="num">On hand</th><th className="num">Reserved</th><th className="num">Available</th><th className="num">Unit cost</th></tr></thead>
              <tbody>
                {rows.map((p) => (
                  <tr key={p.id}>
                    <td>
                      <Link to={`/inventory/parts/${p.id}`} className="mono">{p.number}</Link>
                      <div>{p.name}{p.active ? null : <> <StatusPill kind="none">Archived</StatusPill></>}</div>
                    </td>
                    <td>{p.category || <span className="muted">—</span>}</td>
                    <td>{p.compatibleTypeIds.length ? p.compatibleTypeIds.map(typeName).join(', ') : <span className="muted">Any</span>}</td>
                    <td className="num mono">{formatQty(p.onHand, p.unit)}</td>
                    <td className="num mono">{formatQty(p.reserved)}</td>
                    <td className="num mono">{formatQty(p.available)}</td>
                    <td className="num mono">{formatMoney(p.unitCost)}</td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        ) : null}
        <Pager page={query.page} pageSize={query.pageSize} total={page.data?.total ?? 0} noun="parts" onPage={(n) => f.set({ page: String(n) })} />
      </section>

      {creating ? <PartDialog part={null} onClose={() => setCreating(false)} onSaved={(p) => navigate(`/inventory/parts/${p.id}`)} /> : null}
    </div>
  );
}

export function PartDetailPage() {
  const { id = '' } = useParams();
  const { inventory, catalog } = useAssetApis();
  const [part, reload] = useLoad(() => inventory.part(id), [inventory, id]);
  const [stock, reloadStock] = useLoad(() => inventory.stock({ partId: id }), [inventory, id]);
  const [moves, reloadMoves] = useLoad(() => inventory.movements({ ...ALL_MOVEMENTS, partId: id, pageSize: 10 }), [inventory, id]);
  const [types] = useLoad(() => catalog.types(true), [catalog]);
  const [editing, setEditing] = useState(false);
  const [busy, setBusy] = useState(false);
  const [message, setMessage] = useState<{ kind: 'ok' | 'error'; text: string } | null>(null);
  const editReason = useManageReason('change parts');
  const p = part.data;

  if (part.status === 'error' && !p) {
    return <div className="page"><Notice kind="error" action={<Button size="sm" onClick={reload}>Try again</Button>}>The part didn't load: {part.error.message}</Notice></div>;
  }
  if (!p) return <div className="page"><p className="muted" role="status">Loading the part…</p></div>;

  const archive = async () => {
    setBusy(true);
    setMessage(null);
    try {
      const next = p.active ? await inventory.archivePart(p.id) : await inventory.restorePart(p.id);
      setMessage({ kind: 'ok', text: next.active ? `${next.number} is back in use.` : `${next.number} is archived. It stays in the history.` });
      reload();
    } catch (err) {
      setMessage({ kind: 'error', text: errorText(err, 'That did not work.') });
    } finally {
      setBusy(false);
    }
  };
  const levels = stock.data ?? [];

  return (
    <div className="page">
      <div className="page-head">
        <div style={{ flexGrow: 1 }}>
          <div className="eyebrow"><Link to="/inventory/parts">Parts</Link> · <span className="mono">{p.number}</span></div>
          <h1>{p.name} {p.active ? null : <StatusPill kind="none">Archived</StatusPill>}</h1>
          {p.description ? <p className="muted" style={{ margin: '4px 0 0' }}>{p.description}</p> : null}
        </div>
        <div className="row-actions">
          <Button disabledReason={editReason} onClick={() => setEditing(true)}>Edit</Button>
          <Button busy={busy} disabledReason={editReason ?? (p.active ? p.cannotArchiveReason : null)} onClick={() => void archive()}>{p.active ? 'Archive' : 'Restore'}</Button>
        </div>
      </div>
      {message ? <Notice kind={message.kind} action={<Button size="sm" onClick={() => setMessage(null)}>Dismiss</Button>}>{message.text}</Notice> : null}

      <div className="tiles">
        {[['On hand', p.onHand], ['Reserved for work', p.reserved], ['Available', p.available]].map(([label, value]) => (
          <div key={label} className="card tile">
            <span className="tile-label">{label}</span>
            <span className="mono tile-value">{formatQty(value as number)}</span>
            <span className="tile-note">{p.unit}, over the stores you can see</span>
          </div>
        ))}
      </div>

      <section className="card" aria-label="Details">
        <div className="toolbar"><h2 className="card-title">Details</h2></div>
        <dl className="kv-list">
          <div className="kv"><dt>Unit</dt><dd>{p.unit}</dd></div>
          <div className="kv"><dt>Category</dt><dd>{p.category || '—'}</dd></div>
          <div className="kv"><dt>Unit cost</dt><dd className="mono">{formatMoney(p.unitCost)}</dd></div>
          <div className="kv"><dt>Fits</dt><dd>{p.compatibleTypeIds.length ? p.compatibleTypeIds.map((t) => types.data?.find((x) => x.id === t)?.name ?? '…').join(', ') : 'Any asset type'}</dd></div>
        </dl>
      </section>

      <section className="card" aria-label="Stock by store">
        <div className="toolbar"><h2 className="card-title">Stock by store</h2></div>
        <ListStates state={stock} count={levels.length} reload={reloadStock} noun="stock"
          empty={<><strong>Not stocked anywhere yet</strong><span>Receive it into a store from Movements.</span></>} />
        {levels.length > 0 ? (
          <div className="table-scroll">
            <table className="data" style={{ minWidth: 560 }}>
              <thead><tr><th>Store</th><th>Bin</th><th className="num">On hand</th><th className="num">Reserved</th><th className="num">Available</th><th className="num">Minimum</th></tr></thead>
              <tbody>
                {levels.map((l) => (
                  <tr key={l.store.id}>
                    <td>{l.store.name} {l.low ? <StatusPill kind="warn">Low</StatusPill> : null}</td>
                    <td className="mono">{l.bin || '—'}</td>
                    <td className="num mono">{formatQty(l.onHand)}</td>
                    <td className="num mono">{formatQty(l.reserved)}</td>
                    <td className="num mono">{formatQty(l.available)}</td>
                    <td className="num mono">{formatQty(l.minLevel)}</td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        ) : null}
      </section>

      <section className="card" aria-label="Recent movements">
        <div className="toolbar"><h2 className="card-title">Recent movements</h2></div>
        <ListStates state={moves} count={moves.data?.items.length ?? 0} reload={reloadMoves} noun="movements" empty={<strong>No movements yet</strong>} />
        {moves.data?.items.length ? (
          <div className="table-scroll">
            <table className="data" style={{ minWidth: 560 }}>
              <thead><tr><th>When</th><th>What</th><th>Store</th><th className="num">Change</th><th>Why</th></tr></thead>
              <tbody>
                {moves.data.items.map((m) => (
                  <tr key={m.id}>
                    <td>{formatWhen(m.at)}</td>
                    <td>{MOVEMENT_LABELS[m.kind]}</td>
                    <td>{m.store.name}</td>
                    <td className="num mono">{m.quantity > 0 ? '+' : ''}{formatQty(m.quantity)}</td>
                    <td>{m.reason || <span className="muted">—</span>}</td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        ) : null}
        <p className="foot-note"><Link to={`/inventory/movements?part=${p.id}`}>All movements of {p.number}</Link></p>
      </section>

      {editing ? <PartDialog part={p} onClose={() => setEditing(false)} onSaved={() => { setEditing(false); setMessage({ kind: 'ok', text: 'The part is saved.' }); reload(); }} /> : null}
    </div>
  );
}

type PartField = 'number' | 'name' | 'unit' | 'unitCost' | 'category';

export function PartDialog({ part, onClose, onSaved }: { part: Part | null; onClose: () => void; onSaved: (p: Part) => void }) {
  const { inventory, catalog } = useAssetApis();
  const [types] = useLoad(() => catalog.types(false), [catalog]);
  const [form, setForm] = useState({
    number: part?.number ?? '', name: part?.name ?? '', description: part?.description ?? '', unit: part?.unit ?? 'each',
    category: part?.category ?? '', compatibleTypeIds: part?.compatibleTypeIds ?? [], unitCost: part ? String(part.unitCost) : '',
  });
  const [errors, setErrors] = useState<Partial<Record<PartField, string>>>({});
  const [formError, setFormError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  const set = (k: keyof typeof form, v: string | string[]) => { setForm({ ...form, [k]: v }); setErrors({ ...errors, [k]: undefined }); };

  async function submit(e: FormEvent) {
    e.preventDefault();
    const found: typeof errors = {};
    if (!form.number.trim()) found.number = 'Give the part a number, e.g. FLT-2020.';
    if (!form.name.trim()) found.name = 'Give the part a name.';
    const cost = form.unitCost.trim() === '' ? 0 : Number(form.unitCost);
    if (Number.isNaN(cost) || cost < 0) found.unitCost = 'Enter a cost of 0 or more, e.g. 12.50.';
    setErrors(found);
    setFormError(null);
    if (Object.keys(found).length) return;
    setBusy(true);
    const body: PartInput = { ...form, number: form.number.trim(), name: form.name.trim(), category: form.category.trim(), unitCost: cost };
    try {
      onSaved(part ? await inventory.updatePart(part.id, body) : await inventory.createPart(body));
    } catch (err) {
      if (err instanceof ApiError && Object.keys(err.fieldErrors).length) {
        setErrors({ number: err.field('number'), name: err.field('name'), unit: err.field('unit'), unitCost: err.field('unitCost'), category: err.field('category') });
      } else setFormError(errorText(err, 'The part could not be saved.'));
      setBusy(false);
    }
  }

  return (
    <Dialog title={part ? `Edit ${part.number}` : 'New part'} onClose={onClose}>
      <form onSubmit={submit} noValidate className="stack-form">
        {formError ? <Notice kind="error">{formError}</Notice> : null}
        <div className="form-row">
          <Field label="Part number" required error={errors.number} style={{ flex: '1 1 160px' }}>
            <input className="input mono" value={form.number} onChange={(e) => set('number', e.target.value.toUpperCase())} />
          </Field>
          <Field label="Name" required error={errors.name} style={{ flex: '2 1 220px' }}>
            <input className="input" value={form.name} onChange={(e) => set('name', e.target.value)} />
          </Field>
        </div>
        <Field label="Description">
          <textarea className="input" rows={2} value={form.description} onChange={(e) => set('description', e.target.value)} />
        </Field>
        <div className="form-row">
          <Field label="Unit" required error={errors.unit} hint={part ? 'Changing the unit doesn\'t convert stock already counted.' : '"each" is counted in whole numbers.'} style={{ flex: '1 1 140px' }}>
            <select className="input" value={form.unit} onChange={(e) => set('unit', e.target.value)}>
              {[...new Set([...UNITS, form.unit])].map((u) => <option key={u} value={u}>{u}</option>)}
            </select>
          </Field>
          <Field label="Category" error={errors.category} style={{ flex: '1 1 140px' }}>
            <input className="input" value={form.category} onChange={(e) => set('category', e.target.value)} placeholder="e.g. Filters" />
          </Field>
          <Field label="Unit cost" error={errors.unitCost} style={{ flex: '1 1 120px' }}>
            <input className="input mono" inputMode="decimal" value={form.unitCost} onChange={(e) => set('unitCost', e.target.value)} placeholder="0.00" />
          </Field>
        </div>
        <fieldset className="check-group">
          <legend>Fits these asset types</legend>
          <span className="field-hint">Leave all unticked when the part fits anything.</span>
          {(types.data ?? []).map((t) => (
            <label key={t.id} className="check-row" style={{ padding: 0 }}>
              <input type="checkbox" checked={form.compatibleTypeIds.includes(t.id)}
                onChange={(e) => set('compatibleTypeIds', e.target.checked ? [...form.compatibleTypeIds, t.id] : form.compatibleTypeIds.filter((x) => x !== t.id))} />
              {t.name}
            </label>
          ))}
        </fieldset>
        <div className="dialog-actions">
          <Button onClick={onClose}>Cancel</Button>
          <Button type="submit" variant="primary" busy={busy}>{busy ? 'Saving…' : part ? 'Save part' : 'Add part'}</Button>
        </div>
      </form>
    </Dialog>
  );
}
