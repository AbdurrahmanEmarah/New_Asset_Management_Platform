import { useState } from 'react';
import { Link, useNavigate, useSearchParams } from 'react-router';
import { useDebounced, useLoad } from '../../../../shared/hooks';
import { Button, Notice, PlusIcon, StatusPill } from '../../../../shared/ui';
import { useAssetApis } from '../api/context';
import { BOARD_COLUMNS, PRIORITY, WORK_STATUS, type WorkOrderQuery, type WorkOrderStatus, type WorkOrderSummary } from '../api/workorders';
import { needs, useMe } from '../me';
import { formatDate, useLookups } from './assetFormat';
import { RaiseWorkOrderDialog } from './RaiseWorkOrderDialog';

const PAGE_SIZE = 25;
const BOARD_SIZE = 200;

/** Filters live in the address, so the dashboard can link straight to "overdue" or "mine". */
export function useWorkQuery() {
  const [params, setParams] = useSearchParams();
  const query: WorkOrderQuery = {
    status: (params.get('status') as WorkOrderStatus | null) || null,
    siteId: params.get('site'),
    assigneeId: params.get('assignee'),
    assetId: params.get('asset'),
    overdue: params.get('overdue') === '1',
    mine: params.get('mine') === '1',
    search: params.get('q') ?? '',
    page: Math.max(1, Number(params.get('page') ?? '1') || 1),
    pageSize: PAGE_SIZE,
  };
  const update = (patch: Record<string, string | null>, keepPage = false) => {
    const next = new URLSearchParams(params);
    for (const [k, v] of Object.entries(patch)) {
      if (v === null || v === '') next.delete(k);
      else next.set(k, v);
    }
    if (!keepPage) next.delete('page');
    setParams(next, { replace: true });
  };
  return { query, view: params.get('view') === 'board' ? 'board' as const : 'list' as const, update };
}

export function dueLabel(w: Pick<WorkOrderSummary, 'dueOn' | 'overdue'>) {
  if (!w.dueOn) return { text: 'No due date', kind: 'muted' };
  return { text: w.overdue ? `Overdue · ${formatDate(w.dueOn)}` : formatDate(w.dueOn), kind: w.overdue ? 'fault' : 'muted' };
}

export function WorkOrdersPage() {
  const { workorders } = useAssetApis();
  const me = useMe();
  const navigate = useNavigate();
  const { query, view, update } = useWorkQuery();
  const [search, setSearch] = useState(query.search);
  const debounced = useDebounced(search);
  const effective = { ...query, search: debounced, ...(view === 'board' ? { status: null, page: 1, pageSize: BOARD_SIZE } : {}) };
  const [page, reload] = useLoad(() => workorders.list(effective), [workorders, JSON.stringify(effective)]);
  const { sites, peopleList } = useLookups();
  const [raising, setRaising] = useState(false);

  const rows = page.data?.items ?? [];
  const total = page.data?.total ?? 0;
  const first = total === 0 ? 0 : (query.page - 1) * PAGE_SIZE + 1;
  const last = Math.min(total, query.page * PAGE_SIZE);
  const filtering = Boolean(query.status || query.siteId || query.assigneeId || query.assetId || query.overdue || query.mine || debounced.trim());
  const site = (id: string | null) => sites.find((s) => s.id === id)?.name ?? '–';
  const raiseReason = needs(me, 'workorders.request', 'raise work requests');
  const assetFilter = query.assetId ? rows[0]?.asset ?? null : null;

  return (
    <div className="page">
      <div className="page-head">
        <div style={{ flexGrow: 1 }}>
          <h1>Work orders</h1>
          <p className="muted" style={{ margin: '4px 0 0' }}>
            {page.data ? `${total.toLocaleString('en-US')} ${filtering ? 'matching' : 'in total'}.` : ' '} The buttons on each work order move it on, and each move needs the matching permission.
          </p>
        </div>
        <div className="segmented" role="radiogroup" aria-label="View">
          <button type="button" role="radio" aria-checked={view === 'list'} onClick={() => update({ view: null })}>List</button>
          <button type="button" role="radio" aria-checked={view === 'board'} onClick={() => update({ view: 'board' })}>Board</button>
        </div>
        <Button variant="primary" disabledReason={raiseReason} onClick={() => setRaising(true)}><PlusIcon /> New work order</Button>
      </div>

      <section className="card" aria-label="Work orders">
        <div className="toolbar register-filters">
          <label className="visually-hidden" htmlFor="wo-search">Search by number or title</label>
          <input id="wo-search" className="input" style={{ maxWidth: 240 }} placeholder="Search by number or title" value={search}
            onChange={(e) => { setSearch(e.target.value); update({ q: e.target.value }); }} />
          {view === 'list' ? (
            <label className="inline-field">Status
              <select className="input" value={query.status ?? ''} onChange={(e) => update({ status: e.target.value })}>
                <option value="">All statuses</option>
                {(Object.keys(WORK_STATUS) as WorkOrderStatus[]).map((s) => <option key={s} value={s}>{WORK_STATUS[s].label}</option>)}
              </select>
            </label>
          ) : null}
          <label className="inline-field">Site
            <select className="input" value={query.siteId ?? ''} onChange={(e) => update({ site: e.target.value })}>
              <option value="">All sites</option>
              {sites.map((s) => <option key={s.id} value={s.id}>{s.name}</option>)}
            </select>
          </label>
          <label className="inline-field">Assignee
            <select className="input" value={query.assigneeId ?? ''} onChange={(e) => update({ assignee: e.target.value })}>
              <option value="">Anyone</option>
              {peopleList.filter((p) => p.status === 'active').map((p) => <option key={p.id} value={p.id}>{p.name}</option>)}
            </select>
          </label>
          <label className="check-row" style={{ padding: 0, fontSize: 14 }}>
            <input type="checkbox" checked={query.overdue} onChange={(e) => update({ overdue: e.target.checked ? '1' : null })} />Overdue
          </label>
          <label className="check-row" style={{ padding: 0, fontSize: 14 }}>
            <input type="checkbox" checked={query.mine} onChange={(e) => update({ mine: e.target.checked ? '1' : null })} />Mine
          </label>
          {query.assetId ? (
            <Button size="sm" onClick={() => update({ asset: null })} aria-label="Stop showing only one asset">
              Asset: {assetFilter ? assetFilter.tag : 'one asset'} ×
            </Button>
          ) : null}
        </div>

        {page.status === 'error' ? (
          <div style={{ padding: 16 }}>
            <Notice kind="error" action={<Button size="sm" onClick={reload}>Try again</Button>}>Work orders didn't load: {page.error.message}</Notice>
          </div>
        ) : null}
        {page.status === 'loading' && rows.length === 0 ? <p className="muted" style={{ padding: 16, margin: 0 }}>Loading work orders…</p> : null}
        {page.status === 'ready' && rows.length === 0 ? (
          <div className="empty">
            <strong>{filtering ? 'No work orders match' : 'No work orders yet'}</strong>
            <span>{filtering ? 'Try another search or filter.' : 'Raise one from here or from an asset ("Report a fault"). Planned work appears once a maintenance schedule is due.'}</span>
          </div>
        ) : null}

        {rows.length > 0 && view === 'list' ? (
          <>
            <div className="table-scroll">
              <table className="data" style={{ minWidth: 980 }}>
                <thead><tr><th>Number</th><th>Title</th><th>Asset</th><th>Site</th><th>Status</th><th>Priority</th><th>Assignee</th><th>Due</th></tr></thead>
                <tbody>
                  {rows.map((w) => {
                    const due = dueLabel(w);
                    return (
                      <tr key={w.id}>
                        <td><Link className="mono asset-tag" to={`/work-orders/${w.id}`}>{w.number}</Link></td>
                        <td><Link className="asset-name" to={`/work-orders/${w.id}`}>{w.title}</Link>{w.scheduleId ? <span className="muted" style={{ fontSize: 12 }}> · planned</span> : null}</td>
                        <td><Link className="mono" to={`/assets/${w.asset.id}`}>{w.asset.tag}</Link> <span className="muted">{w.asset.name}</span></td>
                        <td className="muted">{site(w.siteId)}</td>
                        <td><StatusPill kind={WORK_STATUS[w.status].kind}>{WORK_STATUS[w.status].label}</StatusPill></td>
                        <td><StatusPill kind={PRIORITY[w.priority].kind}>{PRIORITY[w.priority].label}</StatusPill></td>
                        <td className={w.assignee ? undefined : 'muted'}>{w.assignee?.name ?? 'Unassigned'}</td>
                        <td className="mono" style={{ whiteSpace: 'nowrap', color: due.kind === 'fault' ? 'var(--fault)' : 'var(--muted)' }}>{due.text}</td>
                      </tr>
                    );
                  })}
                </tbody>
              </table>
            </div>
            <div className="pager">
              <span className="muted" role="status">{first}–{last} of {total.toLocaleString('en-US')} work orders</span>
              <Button size="sm" disabledReason={query.page <= 1 ? 'This is the first page.' : null} onClick={() => update({ page: String(query.page - 1) }, true)}>Previous</Button>
              <Button size="sm" disabledReason={last >= total ? 'This is the last page.' : null} onClick={() => update({ page: String(query.page + 1) }, true)}>Next</Button>
            </div>
          </>
        ) : null}

        {rows.length > 0 && view === 'board' ? <Board rows={rows} site={site} total={total} /> : null}
      </section>

      {raising ? <RaiseWorkOrderDialog onClose={() => setRaising(false)} onRaised={(w) => navigate(`/work-orders/${w.id}`, { state: { message: `${w.number} was raised.` } })} /> : null}
    </div>
  );
}

function Board({ rows, site, total }: { rows: WorkOrderSummary[]; site: (id: string | null) => string; total: number }) {
  return (
    <>
      <div className="board">
        {BOARD_COLUMNS.map((status) => {
          const cards = rows.filter((w) => w.status === status);
          const meta = WORK_STATUS[status];
          return (
            <section key={status} className="board-col" aria-label={meta.label}>
              <div className="board-col-head">
                <span className={`shape shape-${meta.kind}`} style={{ color: `var(--${meta.kind})` }} aria-hidden="true" />
                <h2>{meta.label}</h2>
                <span className="mono muted" style={{ marginLeft: 'auto' }}>{cards.length}</span>
              </div>
              {cards.length === 0 ? <div className="board-empty">Nothing here</div> : null}
              {cards.map((w) => {
                const due = dueLabel(w);
                return (
                  <article key={w.id} className="wo-card">
                    <div style={{ display: 'flex', alignItems: 'center', gap: 6 }}>
                      <Link className="mono asset-tag" to={`/work-orders/${w.id}`}>{w.number}</Link>
                      <span style={{ marginLeft: 'auto' }}><StatusPill kind={PRIORITY[w.priority].kind}>{PRIORITY[w.priority].label}</StatusPill></span>
                    </div>
                    <Link className="wo-card-title" to={`/work-orders/${w.id}`}>{w.title}</Link>
                    <div className="muted" style={{ fontSize: 12.5 }}><span className="mono">{w.asset.tag}</span> · {site(w.siteId)}</div>
                    <div style={{ display: 'flex', gap: 8, fontSize: 12.5 }}>
                      <span className="muted" style={{ flexGrow: 1 }}>{w.assignee?.name ?? 'Unassigned'}</span>
                      <span className="mono" style={{ color: due.kind === 'fault' ? 'var(--fault)' : 'var(--muted)' }}>{due.text}</span>
                    </div>
                  </article>
                );
              })}
            </section>
          );
        })}
      </div>
      {total > rows.length ? <p className="muted foot-note">The board shows the newest {rows.length} of {total}. Use the list view and its filters to find older work.</p> : null}
      <p className="muted foot-note">Closed and cancelled work orders are in the list view.</p>
    </>
  );
}
