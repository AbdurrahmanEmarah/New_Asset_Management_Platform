import type { ReactNode } from 'react';
import { NavLink, Outlet, useSearchParams } from 'react-router';
import type { Loadable } from '../../../../../shared/hooks';
import { useLoad } from '../../../../../shared/hooks';
import { Button, Notice } from '../../../../../shared/ui';
import { useAssetApis } from '../../api/context';
import { INVENTORY_MANAGE, INVENTORY_READ, PURCHASING_APPROVE } from '../../api/inventory';
import { can, needs, useMe } from '../../me';

export const INVENTORY_NAV = [
  { label: 'Parts', to: '/inventory/parts' },
  { label: 'Stock', to: '/inventory/stock' },
  { label: 'Movements', to: '/inventory/movements' },
  { label: 'Purchase requests', to: '/inventory/purchases' },
  { label: 'Stores', to: '/inventory/stores' },
];

/** Inventory with its own side nav. People without any inventory permission get a sentence, not empty lists. */
export function InventoryLayout() {
  const me = useMe();
  const allowed = [INVENTORY_READ, INVENTORY_MANAGE, PURCHASING_APPROVE].some((p) => can(me, p)) || Boolean(me.supportSession);
  return (
    <div className="settings">
      <nav aria-label="Inventory" className="settings-nav">
        <div className="settings-group">
          <div className="eyebrow settings-heading">Inventory</div>
          {INVENTORY_NAV.map((item) => (
            <NavLink key={item.to} to={item.to} className={({ isActive }) => `sidelink${isActive ? ' sidelink-on' : ''}`}>{item.label}</NavLink>
          ))}
        </div>
      </nav>
      <main className="settings-main">
        {allowed ? <Outlet /> : (
          <div className="page">
            <Notice kind="info">You need the {INVENTORY_READ} permission to see parts and stock. Ask an Admin.</Notice>
          </div>
        )}
      </main>
    </div>
  );
}

/** Why the signed-in person can't change parts, stores or stock, or null. */
export function useManageReason(what: string): string | null {
  return needs(useMe(), INVENTORY_MANAGE, what);
}

/** The error, loading and empty states of a list; the rows themselves are the caller's. */
export function ListStates<T>({ state, count, reload, noun, empty }: { state: Loadable<T>; count: number; reload: () => void; noun: string; empty: ReactNode }) {
  if (state.status === 'error') {
    return <div style={{ padding: 16 }}><Notice kind="error" action={<Button size="sm" onClick={reload}>Try again</Button>}>{noun[0]!.toUpperCase() + noun.slice(1)} didn't load: {state.error.message}</Notice></div>;
  }
  if (state.status === 'loading' && count === 0) return <p className="muted" role="status" style={{ padding: 16, margin: 0 }}>Loading {noun}…</p>;
  if (state.status === 'ready' && count === 0) return <div className="empty">{empty}</div>;
  return null;
}

export function Pager({ page, pageSize, total, noun, onPage }: { page: number; pageSize: number; total: number; noun: string; onPage: (page: number) => void }) {
  if (total === 0) return null;
  const first = (page - 1) * pageSize + 1;
  const last = Math.min(total, page * pageSize);
  return (
    <div className="pager">
      <span className="muted" role="status">{first}–{last} of {total.toLocaleString('en-US')} {noun}</span>
      <Button size="sm" disabledReason={page <= 1 ? 'This is the first page.' : null} onClick={() => onPage(page - 1)}>Previous</Button>
      <Button size="sm" disabledReason={last >= total ? 'This is the last page.' : null} onClick={() => onPage(page + 1)}>Next</Button>
    </div>
  );
}

/** Filters kept in the address, so a link (from the bell, say) opens the same view. */
export function useFilters<K extends string>() {
  const [params, setParams] = useSearchParams();
  const get = (key: K) => params.get(key);
  const set = (changes: Partial<Record<K | 'page', string | null>>, keepPage = false) => {
    const next = new URLSearchParams(params);
    for (const [k, v] of Object.entries(changes) as [string, string | null][]) {
      if (v) next.set(k, v);
      else next.delete(k);
    }
    if (!keepPage && !('page' in changes)) next.delete('page');
    setParams(next, { replace: true });
  };
  return { get, set, page: Math.max(1, Number(params.get('page')) || 1) };
}

/** All stores the caller can see, for pickers and filters. */
export function useStores() {
  const { inventory } = useAssetApis();
  const [stores, reload] = useLoad(() => inventory.stores(), [inventory]);
  return { stores: stores.data ?? [], state: stores, reload };
}

const dateTime = new Intl.DateTimeFormat('en-GB', { day: 'numeric', month: 'short', year: 'numeric', hour: '2-digit', minute: '2-digit' });
export const formatWhen = (iso: string) => dateTime.format(new Date(iso));
