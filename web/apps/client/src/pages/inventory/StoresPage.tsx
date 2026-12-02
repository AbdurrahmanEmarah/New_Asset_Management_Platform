import { useState, type FormEvent } from 'react';
import { Link } from 'react-router';
import { ApiError } from '../../../../../shared/api/http';
import { errorText } from '../../../../../shared/errors';
import { useLoad } from '../../../../../shared/hooks';
import { Button, Dialog, Field, Notice, PlusIcon, StatusPill } from '../../../../../shared/ui';
import { useApi, useAssetApis } from '../../api/context';
import { formatQty, type StockLevel, type Store } from '../../api/inventory';
import { ListStates, useFilters, useManageReason, useStores } from './common';

export function StoresPage() {
  const { stores, state, reload } = useStores();
  const [editing, setEditing] = useState<Store | 'new' | null>(null);
  const [message, setMessage] = useState<string | null>(null);
  const manageReason = useManageReason('change stores');
  const sites = [...new Set(stores.map((s) => s.siteName))].sort();

  return (
    <div className="page">
      <div className="page-head">
        <div style={{ flexGrow: 1 }}>
          <div className="eyebrow">Inventory · Stores</div>
          <h1>Stores</h1>
          <p className="muted" style={{ margin: '4px 0 0' }}>The stockrooms, cages and vans where parts are kept. Each belongs to one site.</p>
        </div>
        <Button variant="primary" disabledReason={manageReason} onClick={() => { setEditing('new'); setMessage(null); }}><PlusIcon /> New store</Button>
      </div>
      {message ? <Notice kind="ok" action={<Button size="sm" onClick={() => setMessage(null)}>Dismiss</Button>}>{message}</Notice> : null}

      <section className="card" aria-label="Stores">
        <ListStates state={state} count={stores.length} reload={reload} noun="stores"
          empty={<><strong>No stores yet</strong><span>Add a store at one of your sites before you receive parts.</span></>} />
        {stores.length > 0 ? (
          <div className="table-scroll">
            <table className="data" style={{ minWidth: 600 }}>
              <thead><tr><th>Store</th><th>Status</th><th className="num">Parts</th><th className="num">Low</th><th style={{ textAlign: 'right' }}>Actions</th></tr></thead>
              {sites.map((site) => (
                <tbody key={site}>
                  <tr className="group-row"><th colSpan={5} scope="colgroup">{site}</th></tr>
                  {stores.filter((s) => s.siteName === site).map((s) => (
                    <tr key={s.id}>
                      <td><strong>{s.name}</strong></td>
                      <td><StatusPill kind={s.active ? 'ok' : 'none'}>{s.active ? 'In use' : 'Not in use'}</StatusPill></td>
                      <td className="num mono">{s.parts}</td>
                      <td className="num mono">{s.lowParts ? <Link to={`/inventory/stock?store=${s.id}&low=1`}>{s.lowParts}</Link> : 0}</td>
                      <td><div className="row-actions"><Button size="sm" disabledReason={manageReason} aria-label={`Edit ${s.name}`} onClick={() => { setEditing(s); setMessage(null); }}>Edit</Button></div></td>
                    </tr>
                  ))}
                </tbody>
              ))}
            </table>
          </div>
        ) : null}
        <p className="muted foot-note">A store must be empty before you stop using it. Its history stays.</p>
      </section>

      {editing ? (
        <StoreDialog store={editing === 'new' ? null : editing} onClose={() => setEditing(null)}
          onSaved={(s, created) => { setEditing(null); setMessage(created ? `${s.name} was added.` : `${s.name} is saved.`); reload(); }} />
      ) : null}
    </div>
  );
}

function StoreDialog({ store, onClose, onSaved }: { store: Store | null; onClose: () => void; onSaved: (s: Store, created: boolean) => void }) {
  const api = useApi();
  const { inventory } = useAssetApis();
  const [sites] = useLoad(() => api.sites(), [api]);
  const [form, setForm] = useState({ siteId: store?.siteId ?? '', name: store?.name ?? '', active: store?.active ?? true });
  const [errors, setErrors] = useState<{ siteId?: string; name?: string }>({});
  const [formError, setFormError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);

  async function submit(e: FormEvent) {
    e.preventDefault();
    const found: typeof errors = {};
    if (!form.siteId) found.siteId = 'Choose the site the store is at.';
    if (!form.name.trim()) found.name = 'Give the store a name, e.g. "Main store".';
    setErrors(found);
    setFormError(null);
    if (Object.keys(found).length) return;
    setBusy(true);
    try {
      const body = { ...form, name: form.name.trim() };
      onSaved(store ? await inventory.updateStore(store.id, body) : await inventory.createStore(body), !store);
    } catch (err) {
      if (err instanceof ApiError && Object.keys(err.fieldErrors).length) setErrors({ siteId: err.field('siteId'), name: err.field('name') });
      else setFormError(errorText(err, 'The store could not be saved.'));
      setBusy(false);
    }
  }

  return (
    <Dialog title={store ? `Edit ${store.name}` : 'New store'} onClose={onClose}>
      <form onSubmit={submit} noValidate className="stack-form">
        {formError ? <Notice kind="error">{formError}</Notice> : null}
        <Field label="Site" required error={errors.siteId} hint={store ? 'A store stays at its site.' : undefined}>
          <select className="input" value={form.siteId} disabled={Boolean(store)} onChange={(e) => { setForm({ ...form, siteId: e.target.value }); setErrors({ ...errors, siteId: undefined }); }}>
            <option value="">{sites.status === 'loading' ? 'Loading sites…' : 'Choose a site'}</option>
            {(sites.data ?? []).filter((s) => s.isActive || s.id === store?.siteId).map((s) => <option key={s.id} value={s.id}>{s.name}</option>)}
          </select>
        </Field>
        <Field label="Name" required error={errors.name}>
          <input className="input" value={form.name} onChange={(e) => { setForm({ ...form, name: e.target.value }); setErrors({ ...errors, name: undefined }); }} />
        </Field>
        {store ? (
          <label className="check-row" style={{ padding: 0 }}>
            <input type="checkbox" checked={form.active} onChange={(e) => setForm({ ...form, active: e.target.checked })} />
            <span style={{ display: 'flex', flexDirection: 'column' }}>
              <span style={{ fontWeight: 600 }}>In use</span>
              <span className="muted" style={{ fontSize: 12.5 }}>Untick to stop using this store. It must hold no stock.</span>
            </span>
          </label>
        ) : null}
        <div className="dialog-actions">
          <Button onClick={onClose}>Cancel</Button>
          <Button type="submit" variant="primary" busy={busy}>{busy ? 'Saving…' : store ? 'Save store' : 'Add store'}</Button>
        </div>
      </form>
    </Dialog>
  );
}

export function StockPage() {
  const { inventory } = useAssetApis();
  const api = useApi();
  const f = useFilters<'store' | 'site' | 'low'>();
  const { stores } = useStores();
  const [sites] = useLoad(() => api.sites(), [api]);
  const query = { storeId: f.get('store'), siteId: f.get('site'), low: f.get('low') === '1' };
  const [stock, reload] = useLoad(() => inventory.stock(query), [inventory, JSON.stringify(query)]);
  const [editing, setEditing] = useState<StockLevel | null>(null);
  const [message, setMessage] = useState<string | null>(null);
  const manageReason = useManageReason('change stock settings');
  const rows = stock.data ?? [];

  return (
    <div className="page">
      <div className="page-head">
        <div style={{ flexGrow: 1 }}>
          <div className="eyebrow">Inventory · Stock</div>
          <h1>Stock</h1>
          <p className="muted" style={{ margin: '4px 0 0' }}>What each store holds. A part is low when what's available drops below its minimum.</p>
        </div>
        <Link className="btn" to="/inventory/movements">Receive, issue or count</Link>
      </div>
      {message ? <Notice kind="ok" action={<Button size="sm" onClick={() => setMessage(null)}>Dismiss</Button>}>{message}</Notice> : null}

      <section className="card" aria-label="Stock levels">
        <div className="toolbar">
          <label className="inline-field">Site
            <select className="input" value={query.siteId ?? ''} onChange={(e) => f.set({ site: e.target.value, store: null })}>
              <option value="">All sites</option>
              {(sites.data ?? []).map((s) => <option key={s.id} value={s.id}>{s.name}</option>)}
            </select>
          </label>
          <label className="inline-field">Store
            <select className="input" value={query.storeId ?? ''} onChange={(e) => f.set({ store: e.target.value })}>
              <option value="">All stores</option>
              {stores.filter((s) => !query.siteId || s.siteId === query.siteId).map((s) => <option key={s.id} value={s.id}>{s.name}</option>)}
            </select>
          </label>
          <label className="check-row" style={{ padding: 0, fontSize: 14 }}>
            <input type="checkbox" checked={query.low} onChange={(e) => f.set({ low: e.target.checked ? '1' : null })} />
            Low only
          </label>
        </div>
        <ListStates state={stock} count={rows.length} reload={reload} noun="stock"
          empty={query.low ? <><strong>Nothing is low</strong><span>Every part is above its minimum level.</span></> : <><strong>No stock here yet</strong><span>Receive parts into a store from Movements.</span></>} />
        {rows.length > 0 ? (
          <div className="table-scroll">
            <table className="data" style={{ minWidth: 820 }}>
              <thead><tr><th>Part</th><th>Store</th><th>Bin</th><th className="num">On hand</th><th className="num">Reserved</th><th className="num">Available</th><th className="num">Minimum</th><th className="num">Reorder qty</th><th style={{ textAlign: 'right' }}>Actions</th></tr></thead>
              <tbody>
                {rows.map((l) => (
                  <tr key={`${l.store.id}:${l.part.id}`} className={l.low ? 'row-low' : undefined}>
                    <td>
                      <Link to={`/inventory/parts/${l.part.id}`} className="mono">{l.part.number}</Link>
                      <div>{l.part.name} {l.low ? <StatusPill kind="warn">Low</StatusPill> : null}</div>
                    </td>
                    <td>{l.store.name}</td>
                    <td className="mono">{l.bin || '—'}</td>
                    <td className="num mono">{formatQty(l.onHand, l.part.unit)}</td>
                    <td className="num mono">{formatQty(l.reserved)}</td>
                    <td className="num mono">{formatQty(l.available)}</td>
                    <td className="num mono">{formatQty(l.minLevel)}</td>
                    <td className="num mono">{formatQty(l.reorderQuantity)}</td>
                    <td><div className="row-actions"><Button size="sm" disabledReason={manageReason} aria-label={`Edit settings for ${l.part.number} in ${l.store.name}`} onClick={() => { setEditing(l); setMessage(null); }}>Settings</Button></div></td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        ) : null}
      </section>
      {editing ? <StockSettingsDialog level={editing} onClose={() => setEditing(null)} onSaved={(l) => { setEditing(null); setMessage(`Settings for ${l.part.number} in ${l.store.name} are saved.`); reload(); }} /> : null}
    </div>
  );
}

function StockSettingsDialog({ level, onClose, onSaved }: { level: StockLevel; onClose: () => void; onSaved: (l: StockLevel) => void }) {
  const { inventory } = useAssetApis();
  const [form, setForm] = useState({ minLevel: String(level.minLevel), reorderQuantity: String(level.reorderQuantity), bin: level.bin });
  const [errors, setErrors] = useState<{ minLevel?: string; reorderQuantity?: string; bin?: string }>({});
  const [formError, setFormError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  const whole = level.part.unit.toLowerCase() === 'each';

  const check = (text: string) => {
    const t = text.trim() || '0';
    if (!/^\d+(\.\d+)?$/.test(t)) return 'Enter a number of 0 or more.';
    if (whole && !Number.isInteger(Number(t))) return 'This part is counted in whole units (each). Enter a whole number.';
    if ((t.split('.')[1]?.length ?? 0) > 3) return 'Use up to 3 decimal places.';
    return null;
  };

  async function submit(e: FormEvent) {
    e.preventDefault();
    const found = { minLevel: check(form.minLevel) ?? undefined, reorderQuantity: check(form.reorderQuantity) ?? undefined };
    setErrors(found);
    setFormError(null);
    if (found.minLevel || found.reorderQuantity) return;
    setBusy(true);
    try {
      onSaved(await inventory.configureStock(level.store.id, level.part.id, { minLevel: Number(form.minLevel || 0), reorderQuantity: Number(form.reorderQuantity || 0), bin: form.bin.trim() }));
    } catch (err) {
      if (err instanceof ApiError && Object.keys(err.fieldErrors).length) setErrors({ minLevel: err.field('minLevel'), reorderQuantity: err.field('reorderQuantity'), bin: err.field('bin') });
      else setFormError(errorText(err, 'The settings could not be saved.'));
      setBusy(false);
    }
  }

  return (
    <Dialog title={`${level.part.number} in ${level.store.name}`} onClose={onClose}>
      <form onSubmit={submit} noValidate className="stack-form">
        {formError ? <Notice kind="error">{formError}</Notice> : null}
        <div className="form-row">
          <Field label={`Minimum level (${level.part.unit})`} error={errors.minLevel} hint="Marked low when what's available drops below this." style={{ flex: '1 1 150px' }}>
            <input className="input mono" inputMode="decimal" value={form.minLevel} onChange={(e) => { setForm({ ...form, minLevel: e.target.value }); setErrors({ ...errors, minLevel: undefined }); }} />
          </Field>
          <Field label={`Reorder quantity (${level.part.unit})`} error={errors.reorderQuantity} hint="Suggested for purchase requests." style={{ flex: '1 1 150px' }}>
            <input className="input mono" inputMode="decimal" value={form.reorderQuantity} onChange={(e) => { setForm({ ...form, reorderQuantity: e.target.value }); setErrors({ ...errors, reorderQuantity: undefined }); }} />
          </Field>
        </div>
        <Field label="Bin" error={errors.bin} hint="Where it sits in the store, e.g. A-01.">
          <input className="input mono" value={form.bin} onChange={(e) => setForm({ ...form, bin: e.target.value })} />
        </Field>
        <div className="dialog-actions">
          <Button onClick={onClose}>Cancel</Button>
          <Button type="submit" variant="primary" busy={busy}>{busy ? 'Saving…' : 'Save settings'}</Button>
        </div>
      </form>
    </Dialog>
  );
}
