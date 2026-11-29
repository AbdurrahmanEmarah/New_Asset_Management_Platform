import { Link } from 'react-router';
import { useLoad } from '../../../../shared/hooks';
import { Button, Notice, StatusPill } from '../../../../shared/ui';
import type { Asset } from '../api/assets';
import { useAssetApis } from '../api/context';
import { ALL_WORK, PRIORITY, WORK_STATUS } from '../api/workorders';
import { dueLabel } from './WorkOrdersPage';

/** The asset's work orders, newest first. TODO: show "Last serviced" once Assets exposes it (asked of Backend). */
export function AssetWorkOrders({ asset }: { asset: Asset }) {
  const { workorders } = useAssetApis();
  const [page, reload] = useLoad(() => workorders.list({ ...ALL_WORK, assetId: asset.id, pageSize: 20 }), [workorders, asset.id]);
  const rows = page.data?.items ?? [];
  return (
    <section className="card" aria-label="Work orders for this asset">
      {page.status === 'error' ? <div style={{ padding: 16 }}><Notice kind="error" action={<Button size="sm" onClick={reload}>Try again</Button>}>Work orders didn't load: {page.error.message}</Notice></div> : null}
      {page.status === 'loading' && rows.length === 0 ? <p className="muted" style={{ padding: 16, margin: 0 }}>Loading work orders…</p> : null}
      {page.status === 'ready' && rows.length === 0 ? <div className="empty"><strong>No work orders for {asset.tag}</strong><span>Use "Report a fault" when something is wrong with it.</span></div> : null}
      {rows.length > 0 ? (
        <div className="table-scroll">
          <table className="data" style={{ minWidth: 720 }}>
            <thead><tr><th>Number</th><th>Title</th><th>Status</th><th>Priority</th><th>Assignee</th><th>Due</th></tr></thead>
            <tbody>
              {rows.map((w) => {
                const due = dueLabel(w);
                return (
                  <tr key={w.id}>
                    <td><Link className="mono asset-tag" to={`/work-orders/${w.id}`}>{w.number}</Link></td>
                    <td><Link className="asset-name" to={`/work-orders/${w.id}`}>{w.title}</Link></td>
                    <td><StatusPill kind={WORK_STATUS[w.status].kind}>{WORK_STATUS[w.status].label}</StatusPill></td>
                    <td><StatusPill kind={PRIORITY[w.priority].kind}>{PRIORITY[w.priority].label}</StatusPill></td>
                    <td className={w.assignee ? undefined : 'muted'}>{w.assignee?.name ?? 'Unassigned'}</td>
                    <td className="mono" style={{ color: due.kind === 'fault' ? 'var(--fault)' : 'var(--muted)', whiteSpace: 'nowrap' }}>{due.text}</td>
                  </tr>
                );
              })}
            </tbody>
          </table>
        </div>
      ) : null}
      {page.data && page.data.total > rows.length ? (
        <p className="muted foot-note"><Link to={`/work-orders?asset=${asset.id}`}>See all {page.data.total} work orders for {asset.tag}</Link></p>
      ) : null}
    </section>
  );
}
