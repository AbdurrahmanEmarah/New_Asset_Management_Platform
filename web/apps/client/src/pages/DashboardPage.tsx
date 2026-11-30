import { Link } from 'react-router';
import { useLoad } from '../../../../shared/hooks';
import { Button, Notice } from '../../../../shared/ui';
import { useAssetApis } from '../api/context';
import { ALL_WORK, type WorkOrderStatus } from '../api/workorders';
import { PERMISSIONS } from '../api/access';
import { lastTwelveMonths } from '../api/reports';
import { can, useMe } from '../me';
import { firstDayOfWeek, weekBounds } from '../week';

const OPEN: WorkOrderStatus[] = ['requested', 'approved', 'assigned', 'in_progress', 'on_hold'];
/**
 * Counts from the list endpoint's totals, one call per open status: open, due this week
 * (dueAfter = the week's first day, dueBefore = the next week's, by the browser's locale), plus overdue and mine.
 */
export function DashboardPage() {
  const { workorders } = useAssetApis();
  const me = useMe();
  const [counts, reload] = useLoad(async () => {
    const one = { ...ALL_WORK, pageSize: 1 };
    const week = weekBounds(new Date(), firstDayOfWeek(navigator.language));
    const [byStatus, overdue, mine, dueByStatus] = await Promise.all([
      Promise.all(OPEN.map((status) => workorders.list({ ...one, status }))),
      workorders.list({ ...one, overdue: true }),
      workorders.list({ ...one, mine: true }),
      Promise.all(OPEN.map((status) => workorders.list({ ...one, status, dueAfter: week.start, dueBefore: week.end }))),
    ]);
    const sum = (pages: { total: number }[]) => pages.reduce((n, p) => n + p.total, 0);
    return { open: sum(byStatus), overdue: overdue.total, mine: mine.total, dueThisWeek: sum(dueByStatus) };
  }, [workorders]);
  const c = counts.data;

  const tiles = [
    { label: 'Open work orders', value: c?.open, note: 'requested, approved, assigned, in progress or on hold', to: '/work-orders?view=board' },
    { label: 'Overdue', value: c?.overdue, note: 'past their due date and still open', to: '/work-orders?overdue=1', alert: Boolean(c?.overdue) },
    { label: 'Due this week', value: c?.dueThisWeek, note: 'open work due this calendar week', to: '/work-orders?view=board' },
    { label: 'Assigned to me', value: c?.mine, note: 'your work orders', to: '/work-orders?mine=1' },
  ];

  return (
    <div className="page">
      <div className="page-head">
        <div>
          <div className="eyebrow">{me.company.name}</div>
          <h1>Dashboard</h1>
          <p className="muted" style={{ margin: '4px 0 0' }}>Hello, {me.name.split(' ')[0]}. Here's the work at your sites.</p>
        </div>
      </div>
      {counts.status === 'error' ? (
        <Notice kind="error" action={<Button size="sm" onClick={reload}>Try again</Button>}>The counts didn't load: {counts.error.message}</Notice>
      ) : null}
      <div className="tiles">
        {tiles.map((t) => (
          <Link key={t.label} to={t.to} className="card tile tile-link" aria-label={`${t.label}: ${t.value ?? 'loading'}`}>
            <span className="tile-label">{t.label}</span>
            <span className="mono tile-value" style={t.alert ? { color: 'var(--fault)' } : undefined}>{t.value ?? (counts.status === 'loading' ? '…' : '–')}</span>
            <span className="tile-note">{t.note}</span>
          </Link>
        ))}
      </div>
      {can(me, PERMISSIONS.viewReports) || me.supportSession ? <ReportTiles /> : null}
    </div>
  );
}

const pct = new Intl.NumberFormat('en-US', { maximumFractionDigits: 1 });

/** PM compliance this month and MTTR over the last 12 months, from the reports; each tile opens its report. */
function ReportTiles() {
  const { reports } = useAssetApis();
  const [kpis, reload] = useLoad(async () => {
    const now = new Date();
    const today = now.toISOString().slice(0, 10);
    const [pm, mttr] = await Promise.all([reports.pmCompliance({ from: `${today.slice(0, 7)}-01`, to: today }, null), reports.mttr(lastTwelveMonths(now), null)]);
    const counted = pm.reduce((n, r) => n + r.due - r.pending, 0);
    const onTime = pm.reduce((n, r) => n + r.onTime, 0);
    const repairs = mttr.reduce((n, r) => n + r.repairs, 0);
    const hours = mttr.reduce((n, r) => n + r.meanHours * r.repairs, 0);
    return { compliance: counted ? (onTime / counted) * 100 : null, counted, mttr: repairs ? hours / repairs : null, repairs };
  }, [reports]);
  const k = kpis.data;
  const loading = kpis.status === 'loading' && !k;
  const tiles = [
    { label: 'PM compliance this month', value: k ? (k.compliance === null ? '–' : `${pct.format(k.compliance)}%`) : null,
      note: k ? (k.counted ? `on time, of ${k.counted} planned jobs due` : 'nothing planned has come due yet') : 'planned work done by its due date', to: '/reports?tab=pm',
      warn: k?.compliance !== null && k?.compliance !== undefined && k.compliance < 80 },
    { label: 'Mean time to repair', value: k ? (k.mttr === null ? '–' : `${pct.format(k.mttr)} h`) : null,
      note: k ? (k.repairs ? `over ${k.repairs} repairs in the last 12 months` : 'no repairs completed in the last 12 months') : 'unplanned work, raised to completed', to: '/reports?tab=mttr', warn: false },
  ];
  return (
    <>
      {kpis.status === 'error' ? <Notice kind="error" action={<Button size="sm" onClick={reload}>Try again</Button>}>The report figures didn't load: {kpis.error.message}</Notice> : null}
      <div className="tiles">
        {tiles.map((t) => (
          <Link key={t.label} to={t.to} className="card tile tile-link" aria-label={`${t.label}: ${t.value ?? 'loading'}`}>
            <span className="tile-label">{t.label}</span>
            <span className="mono tile-value" style={t.warn ? { color: 'var(--warn)' } : undefined}>{t.value ?? (loading ? '…' : '–')}</span>
            <span className="tile-note">{t.note}</span>
          </Link>
        ))}
      </div>
    </>
  );
}
