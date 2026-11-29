import { Link } from 'react-router';
import { useLoad } from '../../../../shared/hooks';
import { Button, Notice } from '../../../../shared/ui';
import { useAssetApis } from '../api/context';
import { ALL_WORK, type WorkOrderStatus } from '../api/workorders';
import { useMe } from '../me';

const OPEN: WorkOrderStatus[] = ['requested', 'approved', 'assigned', 'in_progress', 'on_hold'];
const WEEK_SAMPLE = 200;

function isoDay(d: Date) {
  return d.toISOString().slice(0, 10);
}

/**
 * Counts from the list endpoint's totals: open (one call per open status), overdue, mine.
 * "Due this week" counts open work due in the next 7 days among the newest 200 open work orders,
 * because the list can't filter by due date yet (asked of Backend).
 */
export function DashboardPage() {
  const { workorders } = useAssetApis();
  const me = useMe();
  const [counts, reload] = useLoad(async () => {
    const one = { ...ALL_WORK, pageSize: 1 };
    const [byStatus, overdue, mine, recent] = await Promise.all([
      Promise.all(OPEN.map((status) => workorders.list({ ...one, status }))),
      workorders.list({ ...one, overdue: true }),
      workorders.list({ ...one, mine: true }),
      Promise.all(OPEN.map((status) => workorders.list({ ...ALL_WORK, status, pageSize: WEEK_SAMPLE }))),
    ]);
    const today = new Date();
    const inWeek = isoDay(new Date(today.getTime() + 7 * 86_400_000));
    const due = recent.flatMap((p) => p.items).filter((w) => w.dueOn && w.dueOn >= isoDay(today) && w.dueOn <= inWeek).length;
    return { open: byStatus.reduce((n, p) => n + p.total, 0), overdue: overdue.total, mine: mine.total, dueThisWeek: due };
  }, [workorders]);
  const c = counts.data;

  const tiles = [
    { label: 'Open work orders', value: c?.open, note: 'requested, approved, assigned, in progress or on hold', to: '/work-orders?view=board' },
    { label: 'Overdue', value: c?.overdue, note: 'past their due date and still open', to: '/work-orders?overdue=1', alert: Boolean(c?.overdue) },
    { label: 'Due this week', value: c?.dueThisWeek, note: 'open work due in the next 7 days', to: '/work-orders?view=board' },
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
    </div>
  );
}
