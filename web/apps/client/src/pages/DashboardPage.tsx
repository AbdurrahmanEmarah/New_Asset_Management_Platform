import { Link } from 'react-router';
import { useLoad } from '../../../../shared/hooks';
import { Button, Notice } from '../../../../shared/ui';
import { useAssetApis } from '../api/context';
import { ALL_WORK, type WorkOrderStatus } from '../api/workorders';
import { useMe } from '../me';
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
    </div>
  );
}
