import { useState } from 'react';
import { Link, useParams } from 'react-router';
import { errorText } from '../../../../shared/errors';
import { useLoad } from '../../../../shared/hooks';
import { Button, Dialog, Notice, StatusPill, type StatusKind } from '../../../../shared/ui';
import { useApi } from '../api/context';
import type { DeadLetter, HealthStatus } from '../api/tenancy';
import { useMe } from '../me';

const when = new Intl.DateTimeFormat('en-GB', { day: 'numeric', month: 'short', year: 'numeric', hour: '2-digit', minute: '2-digit', second: '2-digit' });
const fmt = (iso: string | null) => (iso ? when.format(new Date(iso)) : '–');
export const HEALTH: Record<HealthStatus, { label: string; kind: StatusKind }> = {
  healthy: { label: 'Healthy', kind: 'ok' },
  degraded: { label: 'Degraded', kind: 'warn' },
  unhealthy: { label: 'Unhealthy', kind: 'fault' },
  unreachable: { label: 'Unreachable', kind: 'fault' },
};
const pill = (status: string) => HEALTH[status as HealthStatus] ?? { label: status, kind: 'none' as const };
export const OPERATE_ONLY = 'Only the Platform Owner and Support staff can see platform health.';

function OperatorsOnly({ children }: { children: React.ReactNode }) {
  const me = useMe();
  if (me.canOperate) return <>{children}</>;
  return <div className="page"><h1>Health &amp; jobs</h1><Notice kind="info">{OPERATE_ONLY}</Notice></div>;
}

/** Health & jobs: each service's health check and its dead-letter queue. */
export function HealthPage() {
  const api = useApi();
  const [health, reload] = useLoad(() => api.health(), [api]);
  const h = health.data;
  return (
    <OperatorsOnly>
      <div className="page">
        <div className="page-head">
          <div style={{ flexGrow: 1 }}>
            <div className="eyebrow">Platform · Health &amp; jobs</div>
            <h1>Health &amp; jobs</h1>
            <p className="muted" style={{ margin: '4px 0 0' }}>
              {h ? <>Checked {fmt(h.checkedAt)}. Overall <StatusPill kind={pill(h.status).kind}>{pill(h.status).label}</StatusPill> · {h.deadLetters.toLocaleString('en-US')} dead letters</> : 'Each service answers a health check and reports messages it couldn\'t handle.'}
            </p>
          </div>
          <Button busy={health.status === 'loading' && Boolean(h)} onClick={reload}>Refresh</Button>
        </div>
        {health.status === 'error' ? <Notice kind="error" action={<Button size="sm" onClick={reload}>Try again</Button>}>Health didn't load: {health.error.message}</Notice> : null}
        <section className="card" aria-label="Services">
          {health.status === 'loading' && !h ? <p className="muted" role="status" style={{ padding: 16, margin: 0 }}>Checking the services…</p> : null}
          {h && h.services.length === 0 ? <div className="empty"><strong>No services reported</strong></div> : null}
          {h && h.services.length > 0 ? (
            <div className="table-scroll">
              <table className="data" style={{ minWidth: 680 }}>
                <thead><tr><th>Service</th><th>Status</th><th>Detail</th><th style={{ textAlign: 'right' }}>Response</th><th style={{ textAlign: 'right' }}>Dead letters</th></tr></thead>
                <tbody>
                  {h.services.map((s) => (
                    <tr key={s.service}>
                      <td><strong className="mono">{s.service}</strong></td>
                      <td><StatusPill kind={pill(s.status).kind}>{pill(s.status).label}</StatusPill></td>
                      <td>{s.detail ?? <span className="muted">—</span>}</td>
                      <td className="mono" style={{ textAlign: 'right' }}>{s.responseMs.toLocaleString('en-US')} ms</td>
                      <td style={{ textAlign: 'right' }}>
                        {s.deadLetters === null ? <span className="muted" title="The service didn't answer, so its queue couldn't be counted.">unknown</span>
                          : <Link to={`/health/${encodeURIComponent(s.service)}`} className="mono" aria-label={`${s.deadLetters} dead letters in ${s.service}`}>{s.deadLetters}</Link>}
                      </td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
          ) : null}
        </section>
      </div>
    </OperatorsOnly>
  );
}

/** One service's dead letters: replay (run again) or discard. */
export function DeadLettersPage() {
  const { service = '' } = useParams();
  const api = useApi();
  const [list, reload] = useLoad(() => api.deadLetters(service), [api, service]);
  const [busy, setBusy] = useState<string | null>(null);
  const [message, setMessage] = useState<{ kind: 'ok' | 'error'; text: string } | null>(null);
  const [discarding, setDiscarding] = useState<DeadLetter | null>(null);
  const [openId, setOpenId] = useState<string | null>(null);
  const rows = list.data?.items ?? [];

  const replay = async (d: DeadLetter) => {
    setBusy(d.id);
    setMessage(null);
    try {
      await api.replayDeadLetter(service, d.id);
      setMessage({ kind: 'ok', text: `${shortType(d.messageType)} is queued to run again.` });
      reload();
    } catch (err) {
      setMessage({ kind: 'error', text: errorText(err, 'The message could not be replayed.') });
    } finally {
      setBusy(null);
    }
  };

  return (
    <OperatorsOnly>
      <div className="page">
        <div className="page-head">
          <div style={{ flexGrow: 1 }}>
            <div className="eyebrow"><Link to="/health">Health &amp; jobs</Link> · <span className="mono">{service}</span></div>
            <h1>Dead letters in {service}</h1>
            <p className="muted" style={{ margin: '4px 0 0' }}>Messages this service failed to handle after its retries. Fix the cause, then replay them; discard only what's no longer needed.</p>
          </div>
          <Button onClick={reload}>Refresh</Button>
        </div>
        {message ? <Notice kind={message.kind} action={<Button size="sm" onClick={() => setMessage(null)}>Dismiss</Button>}>{message.text}</Notice> : null}
        <section className="card" aria-label="Dead letters">
          {list.status === 'error' ? <div style={{ padding: 16 }}><Notice kind="error" action={<Button size="sm" onClick={reload}>Try again</Button>}>Dead letters didn't load: {list.error.message}</Notice></div> : null}
          {list.status === 'loading' && rows.length === 0 ? <p className="muted" role="status" style={{ padding: 16, margin: 0 }}>Loading dead letters…</p> : null}
          {list.status === 'ready' && rows.length === 0 ? <div className="empty"><strong>No dead letters</strong><span>Every message {service} received was handled.</span></div> : null}
          {rows.length > 0 ? (
            <div className="table-scroll">
              <table className="data" style={{ minWidth: 860 }}>
                <thead><tr><th>Message</th><th>Error</th><th>Received</th><th>Failed</th><th style={{ textAlign: 'right' }}>Replays</th><th style={{ textAlign: 'right' }}>Actions</th></tr></thead>
                <tbody>
                  {rows.map((d) => (
                    <tr key={d.id}>
                      <td>
                        <strong className="mono" title={d.messageType}>{shortType(d.messageType)}</strong>
                        {d.source ? <div className="muted" style={{ fontSize: 12.5 }}>from {d.source}</div> : null}
                        {d.queuedForReplay ? <div><StatusPill kind="info">Queued to run again</StatusPill></div> : null}
                      </td>
                      <td style={{ maxWidth: 360 }}>
                        {d.exceptionType ? <span className="mono" style={{ fontSize: 12.5 }}>{shortType(d.exceptionType)}</span> : <span className="muted">—</span>}
                        {d.exceptionMessage ? (
                          <div style={{ fontSize: 13, overflowWrap: 'anywhere' }}>
                            {openId === d.id || d.exceptionMessage.length <= 120 ? d.exceptionMessage : `${d.exceptionMessage.slice(0, 120)}…`}
                            {d.exceptionMessage.length > 120 ? <button type="button" className="linklike" onClick={() => setOpenId(openId === d.id ? null : d.id)}>{openId === d.id ? ' Less' : ' More'}</button> : null}
                          </div>
                        ) : null}
                      </td>
                      <td style={{ whiteSpace: 'nowrap' }}>{fmt(d.receivedAt)}</td>
                      <td style={{ whiteSpace: 'nowrap' }}>{fmt(d.failedAt)}</td>
                      <td className="mono" style={{ textAlign: 'right' }}>{d.replayCount}</td>
                      <td>
                        <div className="row-actions">
                          <Button size="sm" aria-label={`Replay ${d.id}`} busy={busy === d.id} disabledReason={d.queuedForReplay ? 'It is already queued to run again.' : null} onClick={() => void replay(d)}>Replay</Button>
                          <Button size="sm" aria-label={`Discard ${d.id}`} onClick={() => { setDiscarding(d); setMessage(null); }}>Discard</Button>
                        </div>
                      </td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
          ) : null}
        </section>
        {discarding ? (
          <DiscardDialog letter={discarding} onClose={() => setDiscarding(null)}
            run={async () => { await api.discardDeadLetter(service, discarding.id); setDiscarding(null); setMessage({ kind: 'ok', text: `${shortType(discarding.messageType)} was discarded.` }); reload(); }} />
        ) : null}
      </div>
    </OperatorsOnly>
  );
}

function DiscardDialog({ letter, onClose, run }: { letter: DeadLetter; onClose: () => void; run: () => Promise<void> }) {
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  return (
    <Dialog title={`Discard ${shortType(letter.messageType)}?`} onClose={onClose}>
      <div style={{ display: 'flex', flexDirection: 'column', gap: 16 }}>
        {error ? <Notice kind="error">{error}</Notice> : null}
        <p style={{ margin: 0 }}>The message is deleted and never runs. Anything it would have changed stays as it is. This is recorded in the platform audit log.</p>
        <div className="dialog-actions">
          <Button onClick={onClose}>Cancel</Button>
          <Button variant="danger" busy={busy} onClick={() => {
            setBusy(true);
            setError(null);
            run().catch((err: unknown) => { setError(errorText(err, 'The message could not be discarded.')); setBusy(false); });
          }}>Discard message</Button>
        </div>
      </div>
    </Dialog>
  );
}

/** "Inventra.Contracts.AssetChanged" → "AssetChanged". */
function shortType(type: string): string {
  return type.split(/[.+]/).pop() ?? type;
}
