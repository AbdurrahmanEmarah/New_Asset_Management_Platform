import { useState, type ReactNode } from 'react';
import { Link, useSearchParams } from 'react-router';
import { saveFile, type FileDownload } from '../../../../../shared/api/http';
import { errorText } from '../../../../../shared/errors';
import { useLoad } from '../../../../../shared/hooks';
import { Button, Notice, StatusPill } from '../../../../../shared/ui';
import { PERMISSIONS } from '../../api/access';
import { useApi, useAssetApis } from '../../api/context';
import { formatMoney, formatQty } from '../../api/inventory';
import { lastTwelveMonths, periodProblem, type FileFormat, type Period, type UsageGroup } from '../../api/reports';
import { WORK_STATUS, type WorkOrderStatus } from '../../api/workorders';
import { can, useMe } from '../../me';
import { HBarChart, MonthBars } from './Charts';

const TABS = [
  { key: 'work-orders', label: 'Work orders' },
  { key: 'pm', label: 'PM compliance' },
  { key: 'mttr', label: 'MTTR' },
  { key: 'downtime', label: 'Downtime' },
  { key: 'inventory', label: 'Inventory' },
  { key: 'assets', label: 'Assets' },
] as const;
type TabKey = (typeof TABS)[number]['key'];

const one = new Intl.NumberFormat('en-US', { maximumFractionDigits: 1 });
const day = new Intl.DateTimeFormat('en-GB', { day: 'numeric', month: 'short', year: 'numeric', timeZone: 'UTC' });
const fmtDay = (iso: string | null) => (iso ? day.format(new Date(iso.length === 10 ? `${iso}T00:00:00Z` : iso)) : '–');
const monthName = (m: string) => new Date(`${m}-01T00:00:00Z`).toLocaleString('en-GB', { month: 'short', year: 'numeric', timeZone: 'UTC' });

/** Reports: one page with tabs; the period and site apply to every tab that uses them. */
export function ReportsPage() {
  const me = useMe();
  const api = useApi();
  const [params, setParams] = useSearchParams();
  const tab = (TABS.some((t) => t.key === params.get('tab')) ? params.get('tab') : 'work-orders') as TabKey;
  const [defaults] = useState(() => lastTwelveMonths(new Date()));
  const period: Period = { from: params.get('from') ?? defaults.from, to: params.get('to') ?? defaults.to };
  const siteId = params.get('site');
  const [sites] = useLoad(() => api.sites(), [api]);
  const problem = periodProblem(period);
  const update = (changes: Record<string, string | null>) => {
    const next = new URLSearchParams(params);
    for (const [k, v] of Object.entries(changes)) {
      if (v) next.set(k, v);
      else next.delete(k);
    }
    setParams(next, { replace: true });
  };

  if (!can(me, PERMISSIONS.viewReports) && !me.supportSession) {
    return (
      <div className="page">
        <h1>Reports</h1>
        <Notice kind="info">You need the {PERMISSIONS.viewReports} permission to see reports. Ask an Admin.</Notice>
      </div>
    );
  }

  const usesPeriod = tab !== 'assets' && tab !== 'inventory';
  return (
    <div className="page">
      <div className="page-head">
        <div style={{ flexGrow: 1 }}>
          <div className="eyebrow">{me.company.name}</div>
          <h1>Reports</h1>
          <p className="muted" style={{ margin: '4px 0 0' }}>Figures cover the sites you can see. Downloads open in Excel or any spreadsheet.</p>
        </div>
      </div>

      <section className="card" aria-label="Report settings">
        <div className="toolbar">
          <label className="inline-field">From
            <input className="input" type="date" value={period.from} onChange={(e) => update({ from: e.target.value })} />
          </label>
          <label className="inline-field">To
            <input className="input" type="date" value={period.to} onChange={(e) => update({ to: e.target.value })} />
          </label>
          <label className="inline-field">Site
            <select className="input" value={siteId ?? ''} onChange={(e) => update({ site: e.target.value })}>
              <option value="">All sites</option>
              {(sites.data ?? []).map((s) => <option key={s.id} value={s.id}>{s.name}</option>)}
            </select>
          </label>
          {params.get('from') || params.get('to') ? <Button size="sm" onClick={() => update({ from: null, to: null })}>Last 12 months</Button> : null}
          {!usesPeriod ? <span className="muted" style={{ fontSize: 13 }}>This tab doesn't use the period.</span> : null}
        </div>
        {problem ? <div style={{ padding: '0 16px 12px' }}><span className="field-error">{problem}</span></div> : null}
      </section>

      <div role="tablist" aria-label="Reports" className="tabs">
        {TABS.map((t) => (
          <button key={t.key} type="button" role="tab" id={`rtab-${t.key}`} aria-selected={tab === t.key} aria-controls="report-panel" className="tab"
            onClick={() => update({ tab: t.key === 'work-orders' ? null : t.key })}>{t.label}</button>
        ))}
      </div>
      <div id="report-panel" role="tabpanel" aria-labelledby={`rtab-${tab}`} style={{ display: 'flex', flexDirection: 'column', gap: 16 }}>
        {problem && usesPeriod ? <Notice kind="warn">Fix the period to see this report: {problem}</Notice> : (
          <>
            {tab === 'work-orders' ? <WorkOrdersReport period={period} siteId={siteId} /> : null}
            {tab === 'pm' ? <PmReport period={period} siteId={siteId} /> : null}
            {tab === 'mttr' ? <MttrReport period={period} siteId={siteId} /> : null}
            {tab === 'downtime' ? <DowntimeReport period={period} siteId={siteId} /> : null}
            {tab === 'inventory' ? <InventoryReport period={period} siteId={siteId} periodProblem={problem} /> : null}
            {tab === 'assets' ? <AssetsReport siteId={siteId} /> : null}
          </>
        )}
      </div>
    </div>
  );
}

/** CSV and XLSX buttons that fetch with the token and save the file; the server's sentence (409 "narrow the filters") shows as written. */
export function DownloadButtons({ what, run, disabledReason = null, formats = ['csv', 'xlsx'], label = '' }: {
  what: string; label?: string; run: (format: FileFormat) => Promise<FileDownload>; disabledReason?: string | null; formats?: FileFormat[];
}) {
  const [busy, setBusy] = useState<FileFormat | null>(null);
  const [error, setError] = useState<string | null>(null);
  const go = async (format: FileFormat) => {
    setBusy(format);
    setError(null);
    try {
      saveFile(await run(format));
    } catch (err) {
      setError(errorText(err, 'The download did not work.'));
    } finally {
      setBusy(null);
    }
  };
  return (
    <div style={{ display: 'flex', flexDirection: 'column', gap: 8 }}>
      <div className="download-row" role="group" aria-label={`Download ${what}`}>
        {formats.map((f) => (
          <Button key={f} size="sm" busy={busy === f} disabledReason={disabledReason} aria-label={`Download ${what} as ${f.toUpperCase()}`} onClick={() => void go(f)}>
            {busy === f ? 'Preparing…' : `${label}${label ? ' ' : ''}${f.toUpperCase()}`}
          </Button>
        ))}
      </div>
      {error ? <Notice kind="error" action={<Button size="sm" onClick={() => setError(null)}>Dismiss</Button>}>{error}</Notice> : null}
    </div>
  );
}

function States({ state, empty, reload, noun, count }: { state: { status: string; error?: Error }; empty: ReactNode; reload: () => void; noun: string; count: number }) {
  if (state.status === 'error') return <div style={{ padding: 16 }}><Notice kind="error" action={<Button size="sm" onClick={reload}>Try again</Button>}>{noun} didn't load: {state.error?.message}</Notice></div>;
  if (state.status === 'loading' && count === 0) return <p className="muted" role="status" style={{ padding: 16, margin: 0 }}>Loading {noun.toLowerCase()}…</p>;
  if (state.status === 'ready' && count === 0) return <div className="empty">{empty}</div>;
  return null;
}

function Head({ title, children }: { title: string; children?: ReactNode }) {
  return (
    <div className="toolbar" style={{ justifyContent: 'space-between' }}>
      <h2 className="card-title">{title}</h2>
      {children}
    </div>
  );
}

function WorkOrdersReport({ period, siteId }: { period: Period; siteId: string | null }) {
  const { reports, catalog } = useAssetApis();
  const [status, setStatus] = useState<WorkOrderStatus | ''>('');
  const [assetTypeId, setAssetTypeId] = useState('');
  const [types] = useLoad(() => catalog.types(true), [catalog]);
  const filters = { ...period, siteId, status: status || null, assetTypeId: assetTypeId || null };
  const key = JSON.stringify(filters);
  const [paging, setPaging] = useState({ key, page: 1 });
  const current = paging.key === key ? paging.page : 1;
  const [data, reload] = useLoad(() => reports.workOrders({ ...filters, page: current, pageSize: 50 }), [reports, key, current]);
  const rows = data.data?.items ?? [];
  const total = data.data?.total ?? 0;
  const turn = (n: number) => setPaging({ key, page: n });

  return (
    <section className="card" aria-label="Work order history">
      <Head title="Work order history"><DownloadButtons what="work order history" run={(f) => reports.workOrdersFile(filters, f)} /></Head>
      <div className="toolbar">
        <label className="inline-field">Status
          <select className="input" value={status} onChange={(e) => setStatus(e.target.value as WorkOrderStatus | '')}>
            <option value="">All statuses</option>
            {(Object.keys(WORK_STATUS) as WorkOrderStatus[]).map((s) => <option key={s} value={s}>{WORK_STATUS[s].label}</option>)}
          </select>
        </label>
        <label className="inline-field">Asset type
          <select className="input" value={assetTypeId} onChange={(e) => setAssetTypeId(e.target.value)}>
            <option value="">All types</option>
            {(types.data ?? []).map((t) => <option key={t.id} value={t.id}>{t.name}</option>)}
          </select>
        </label>
      </div>
      <States state={data} reload={reload} noun="Work order history" count={rows.length} empty={<><strong>No work raised in this period</strong><span>Try a longer period or other filters.</span></>} />
      {rows.length > 0 ? (
        <div className="table-scroll">
          <table className="data" style={{ minWidth: 1000 }}>
            <thead><tr><th>Work order</th><th>Kind</th><th>Status</th><th>Asset</th><th>Site</th><th>Assigned to</th><th>Raised</th><th>Completed</th><th className="num">Labour (h)</th><th className="num">On hold (h)</th></tr></thead>
            <tbody>
              {rows.map((r) => (
                <tr key={r.id}>
                  <td><Link to={`/work-orders/${r.id}`} className="mono">{r.number}</Link><div>{r.title}</div></td>
                  <td>{r.planned ? 'Planned' : 'Unplanned'}</td>
                  <td><StatusPill kind={WORK_STATUS[r.status]?.kind ?? 'none'}>{WORK_STATUS[r.status]?.label ?? r.status}</StatusPill></td>
                  <td><span className="mono">{r.assetTag}</span><div className="muted" style={{ fontSize: 13 }}>{r.assetType}</div></td>
                  <td>{r.siteName || '–'}</td>
                  <td>{r.assigneeName ?? '–'}</td>
                  <td style={{ whiteSpace: 'nowrap' }}>{fmtDay(r.createdAt)}</td>
                  <td style={{ whiteSpace: 'nowrap' }}>{fmtDay(r.completedAt)}</td>
                  <td className="num mono">{one.format(r.labourMinutes / 60)}</td>
                  <td className="num mono">{one.format(r.hoursOnHold)}</td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      ) : null}
      {total > 0 ? (
        <div className="pager">
          <span className="muted" role="status">{(current - 1) * 50 + 1}–{Math.min(total, current * 50)} of {total.toLocaleString('en-US')} work orders</span>
          <Button size="sm" disabledReason={current <= 1 ? 'This is the first page.' : null} onClick={() => turn(current - 1)}>Previous</Button>
          <Button size="sm" disabledReason={current * 50 >= total ? 'This is the last page.' : null} onClick={() => turn(current + 1)}>Next</Button>
        </div>
      ) : null}
    </section>
  );
}

function PmReport({ period, siteId }: { period: Period; siteId: string | null }) {
  const { reports } = useAssetApis();
  const [data, reload] = useLoad(() => reports.pmCompliance(period, siteId), [reports, period.from, period.to, siteId]);
  const rows = data.data ?? [];
  const sites = [...new Map(rows.map((r) => [r.siteId ?? '', r.siteName || 'No site'])).entries()];
  return (
    <section className="card" aria-label="PM compliance">
      <Head title="Planned maintenance compliance" />
      <p className="muted" style={{ margin: 0, padding: '12px 16px 0', fontSize: 13 }}>
        Compliance is work done by its due date out of the work that came due (pending work isn't counted). Bars below 80% are marked.
      </p>
      <States state={data} reload={reload} noun="PM compliance" count={rows.length} empty={<><strong>No planned maintenance was due</strong><span>Set up schedules under Settings › Maintenance schedules.</span></>} />
      {sites.map(([id, name]) => (
        <div key={id} className="chart-block">
          <h3>{name}</h3>
          <MonthBars title={`PM compliance at ${name}`} points={rows.filter((r) => (r.siteId ?? '') === id).map((r) => ({ month: r.month, percent: r.compliancePercent }))} />
        </div>
      ))}
      {rows.length > 0 ? (
        <div className="table-scroll">
          <table className="data" style={{ minWidth: 720 }}>
            <caption className="visually-hidden">PM compliance by site and month</caption>
            <thead><tr><th>Site</th><th>Month</th><th className="num">Due</th><th className="num">On time</th><th className="num">Late</th><th className="num">Missed</th><th className="num">Pending</th><th className="num">Compliance</th></tr></thead>
            <tbody>
              {rows.map((r) => (
                <tr key={`${r.siteId}:${r.month}`}>
                  <td>{r.siteName || 'No site'}</td>
                  <td>{monthName(r.month)}</td>
                  <td className="num mono">{r.due}</td>
                  <td className="num mono">{r.onTime}</td>
                  <td className="num mono">{r.late}</td>
                  <td className="num mono">{r.missed}</td>
                  <td className="num mono">{r.pending}</td>
                  <td className="num mono">{r.compliancePercent === null ? '–' : `${one.format(r.compliancePercent)}%`}</td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      ) : null}
    </section>
  );
}

function MttrReport({ period, siteId }: { period: Period; siteId: string | null }) {
  const { reports } = useAssetApis();
  const [data, reload] = useLoad(() => reports.mttr(period, siteId), [reports, period.from, period.to, siteId]);
  const rows = [...(data.data ?? [])].sort((a, b) => b.meanHours - a.meanHours);
  return (
    <section className="card" aria-label="Mean time to repair">
      <Head title="Mean time to repair by asset type" />
      <p className="muted" style={{ margin: 0, padding: '12px 16px 0', fontSize: 13 }}>Hours from raised to completed, for unplanned work completed in the period.</p>
      <States state={data} reload={reload} noun="MTTR" count={rows.length} empty={<><strong>No repairs were completed in this period</strong><span>Try a longer period.</span></>} />
      {rows.length > 0 ? (
        <>
          <div className="chart-block"><HBarChart title="Mean hours to repair" unit="h" bars={rows.map((r) => ({ key: r.assetTypeId, label: r.assetType, value: r.meanHours }))} /></div>
          <div className="table-scroll">
            <table className="data" style={{ minWidth: 520 }}>
              <thead><tr><th>Asset type</th><th className="num">Repairs</th><th className="num">Mean (h)</th><th className="num">Longest (h)</th></tr></thead>
              <tbody>
                {rows.map((r) => (
                  <tr key={r.assetTypeId}><td>{r.assetType}</td><td className="num mono">{r.repairs}</td><td className="num mono">{one.format(r.meanHours)}</td><td className="num mono">{one.format(r.maxHours)}</td></tr>
                ))}
              </tbody>
            </table>
          </div>
        </>
      ) : null}
    </section>
  );
}

function DowntimeReport({ period, siteId }: { period: Period; siteId: string | null }) {
  const { reports } = useAssetApis();
  const [data, reload] = useLoad(() => reports.downtime(period, siteId), [reports, period.from, period.to, siteId]);
  const rows = data.data ?? [];
  return (
    <section className="card" aria-label="Downtime">
      <Head title="Downtime: hours on hold by asset" />
      <p className="muted" style={{ margin: 0, padding: '12px 16px 0', fontSize: 13 }}>Time each asset's work orders spent on hold within the period, most first. Work raised before status history was kept has none.</p>
      <States state={data} reload={reload} noun="Downtime" count={rows.length} empty={<><strong>No work was on hold in this period</strong></>} />
      {rows.length > 0 ? (
        <>
          <div className="chart-block"><HBarChart title="Hours on hold, top 10 assets" unit="h" bars={rows.slice(0, 10).map((r) => ({ key: r.assetId, label: `${r.assetTag} ${r.assetName}`, value: r.hoursOnHold }))} /></div>
          <div className="table-scroll">
            <table className="data" style={{ minWidth: 620 }}>
              <thead><tr><th>Asset</th><th>Type</th><th>Site</th><th className="num">Holds</th><th className="num">Hours on hold</th></tr></thead>
              <tbody>
                {rows.map((r) => (
                  <tr key={r.assetId}>
                    <td><Link to={`/assets/${r.assetId}`} className="mono">{r.assetTag}</Link><div>{r.assetName}</div></td>
                    <td>{r.assetType}</td><td>{r.siteName || '–'}</td><td className="num mono">{r.holds}</td><td className="num mono">{one.format(r.hoursOnHold)}</td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        </>
      ) : null}
    </section>
  );
}

const GROUPS: Record<UsageGroup, string> = { work_order: 'Work order', asset: 'Asset', part: 'Part' };

function InventoryReport({ period, siteId, periodProblem: problem }: { period: Period; siteId: string | null; periodProblem: string | null }) {
  const { reports } = useAssetApis();
  const [valuation, reloadValuation] = useLoad(() => reports.stockValuation(siteId), [reports, siteId]);
  const [groupBy, setGroupBy] = useState<UsageGroup>('work_order');
  const [usage, reloadUsage] = useLoad(() => (problem ? Promise.resolve([]) : reports.partsUsage(period, groupBy, siteId)), [reports, period.from, period.to, siteId, groupBy, problem]);
  const stores = valuation.data ?? [];
  const lines = usage.data ?? [];
  const totalValue = stores.reduce((n, s) => n + s.value, 0);
  return (
    <>
      <section className="card" aria-label="Stock valuation">
        <Head title="Stock valuation"><DownloadButtons what="stock valuation" run={(f) => reports.stockValuationFile(siteId, f)} /></Head>
        <p className="muted" style={{ margin: 0, padding: '12px 16px 0', fontSize: 13 }}>On hand today × each part's catalogue cost. The download has one line per part per store.</p>
        <States state={valuation} reload={reloadValuation} noun="Stock valuation" count={stores.length} empty={<><strong>No stock is held</strong></>} />
        {stores.length > 0 ? (
          <>
            <div className="chart-block"><HBarChart title="Stock value by store" unit="" bars={stores.map((s) => ({ key: s.storeId, label: s.storeName, value: s.value }))} /></div>
            <div className="table-scroll">
              <table className="data" style={{ minWidth: 520 }}>
                <thead><tr><th>Store</th><th>Site</th><th className="num">Parts in stock</th><th className="num">Value</th></tr></thead>
                <tbody>
                  {stores.map((s) => <tr key={s.storeId}><td>{s.storeName}</td><td>{s.siteName}</td><td className="num mono">{s.parts}</td><td className="num mono">{formatMoney(s.value)}</td></tr>)}
                </tbody>
              </table>
            </div>
            <div className="line-total"><span>Total</span><span className="mono">{formatMoney(totalValue)}</span></div>
          </>
        ) : null}
      </section>

      <section className="card" aria-label="Parts usage">
        <Head title="Parts used on work orders">
          <DownloadButtons what="parts usage" disabledReason={problem ? `Fix the period first: ${problem}` : null} run={(f) => reports.partsUsageFile(period, groupBy, siteId, f)} />
        </Head>
        <div className="toolbar">
          <label className="inline-field">Group by
            <select className="input" value={groupBy} onChange={(e) => setGroupBy(e.target.value as UsageGroup)}>
              {(Object.keys(GROUPS) as UsageGroup[]).map((g) => <option key={g} value={g}>{GROUPS[g]}</option>)}
            </select>
          </label>
          <span className="muted" style={{ fontSize: 13 }}>Issued minus returned, in the period.</span>
        </div>
        {problem ? <div style={{ padding: 16 }}><Notice kind="warn">Fix the period to see parts usage: {problem}</Notice></div> : (
          <States state={usage} reload={reloadUsage} noun="Parts usage" count={lines.length} empty={<><strong>No parts were used in this period</strong></>} />
        )}
        {lines.length > 0 ? (
          <div className="table-scroll">
            <table className="data" style={{ minWidth: 620 }}>
              <thead><tr><th>{GROUPS[groupBy]}</th><th className="num">Work orders</th><th className="num">Lines</th><th className="num">Quantity</th><th className="num">Value</th></tr></thead>
              <tbody>
                {lines.map((r) => (
                  <tr key={r.key}>
                    <td>{r.label}{r.assetTag && groupBy !== 'part' ? <div className="muted mono" style={{ fontSize: 12.5 }}>{r.assetTag}</div> : null}</td>
                    <td className="num mono">{r.workOrders}</td><td className="num mono">{r.lines}</td><td className="num mono">{formatQty(r.quantity)}</td><td className="num mono">{formatMoney(r.value)}</td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        ) : null}
      </section>
    </>
  );
}

function AssetsReport({ siteId }: { siteId: string | null }) {
  const { reports, catalog } = useAssetApis();
  const [types] = useLoad(() => catalog.types(true), [catalog]);
  const [typeId, setTypeId] = useState('');
  const [includeRetired, setIncludeRetired] = useState(false);
  const [search, setSearch] = useState('');
  return (
    <section className="card" aria-label="Asset register export">
      <Head title="Asset register export"><DownloadButtons what="the asset register" run={(f) => reports.assetsFile({ typeId: typeId || null, siteId, status: null, search, includeRetired }, f)} /></Head>
      <div className="toolbar">
        <label className="inline-field">Type
          <select className="input" value={typeId} onChange={(e) => setTypeId(e.target.value)}>
            <option value="">All types</option>
            {(types.data ?? []).map((t) => <option key={t.id} value={t.id}>{t.name}{t.isArchived ? ' (archived)' : ''}</option>)}
          </select>
        </label>
        <label className="inline-field">Search
          <input className="input" value={search} onChange={(e) => setSearch(e.target.value)} placeholder="Tag or name" />
        </label>
        <label className="check-row" style={{ padding: 0, fontSize: 14 }}>
          <input type="checkbox" checked={includeRetired} onChange={(e) => setIncludeRetired(e.target.checked)} /> Include retired
        </label>
      </div>
      <p className="muted foot-note">
        One row per asset with its tag, name, type, status, site, location, parent, last serviced and dates, then a column for each field.
        You can also export straight from the <Link to="/assets">Assets register</Link> with its filters.
      </p>
    </section>
  );
}
