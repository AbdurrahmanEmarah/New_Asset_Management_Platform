import { useState, type FormEvent, type ReactNode } from 'react';
import { Link, useParams } from 'react-router';
import { ApiError } from '../../../../shared/api/http';
import { errorText } from '../../../../shared/errors';
import { useLoad } from '../../../../shared/hooks';
import { Button, CopyLink, Dialog, Field, Notice, PlusIcon, StatusPill } from '../../../../shared/ui';
import { useApi, useAssetApis } from '../api/context';
import {
  API_KEY_RATE_PER_MINUTE, DELIVERY_STATUS, INTEGRATIONS_MANAGE, KEY_STATUS, covers, eventGroups,
  type ApiKey, type ApiKeyStatus, type Delivery, type DeliveryStatus, type Webhook, type WebhookInput,
} from '../api/integration';
import { can, needs, useMe } from '../me';

const when = new Intl.DateTimeFormat('en-GB', { day: 'numeric', month: 'short', year: 'numeric', hour: '2-digit', minute: '2-digit' });
const fmt = (iso: string | null, none = 'Never') => (iso ? when.format(new Date(iso)) : none);
const day = new Intl.DateTimeFormat('en-GB', { day: 'numeric', month: 'short', year: 'numeric', timeZone: 'UTC' });

function useManage(what: string) {
  return needs(useMe(), INTEGRATIONS_MANAGE, what);
}

function NeedsPermission({ children }: { children: ReactNode }) {
  const me = useMe();
  if (can(me, INTEGRATIONS_MANAGE) || me.supportSession) return <>{children}</>;
  return (
    <div className="page">
      <h1>Integrations</h1>
      <Notice kind="info">You need the {INTEGRATIONS_MANAGE} permission to manage API keys and webhooks. Ask an Admin.</Notice>
    </div>
  );
}

/** Settings › Integrations: API keys and webhooks. */
export function IntegrationsPage() {
  return (
    <NeedsPermission>
      <div className="page">
        <div className="page-head">
          <div style={{ flexGrow: 1 }}>
            <div className="eyebrow">Settings · Integrations</div>
            <h1>Integrations</h1>
            <p className="muted" style={{ margin: '4px 0 0' }}>Let your other systems read and change data with API keys, and tell them about changes with webhooks.</p>
          </div>
        </div>
        <ApiKeysSection />
        <WebhooksSection />
      </div>
    </NeedsPermission>
  );
}

/** Shows a secret once, with Copy, and closes only when the person says they've saved it. */
function SecretDialog({ title, label, value, note, onDone }: { title: string; label: string; value: string; note: ReactNode; onDone: () => void }) {
  return (
    <Dialog title={title} onClose={onDone}>
      <div className="stack-form" style={{ padding: 0 }}>
        <Notice kind="warn">This is the only time it's shown. Copy it now and keep it somewhere safe, such as your password manager.</Notice>
        <CopyLink url={value} label={label} copyLabel="Copy" />
        <div className="muted" style={{ fontSize: 13 }}>{note}</div>
        <div className="dialog-actions"><Button variant="primary" onClick={onDone}>I've saved it</Button></div>
      </div>
    </Dialog>
  );
}

function ConfirmDialog({ title, children, confirm, danger, onClose, run }: {
  title: string; children: ReactNode; confirm: string; danger?: boolean; onClose: () => void; run: () => Promise<void>;
}) {
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const go = async () => {
    setBusy(true);
    setError(null);
    try {
      await run();
    } catch (err) {
      setError(errorText(err, 'That did not work.'));
      setBusy(false);
    }
  };
  return (
    <Dialog title={title} onClose={onClose}>
      <div className="stack-form" style={{ padding: 0 }}>
        {error ? <Notice kind="error">{error}</Notice> : null}
        <div>{children}</div>
        <div className="dialog-actions">
          <Button onClick={onClose}>Cancel</Button>
          <Button variant={danger ? 'danger' : 'primary'} busy={busy} onClick={() => void go()}>{confirm}</Button>
        </div>
      </div>
    </Dialog>
  );
}

// ---- API keys ----

type KeyOpen = { kind: 'new' } | { kind: 'rotate' | 'revoke'; key: ApiKey } | { kind: 'secret'; key: ApiKey; secret: string; rotated: boolean } | null;

function ApiKeysSection() {
  const { integration } = useAssetApis();
  const api = useApi();
  const [keys, reload] = useLoad(() => integration.apiKeys(), [integration]);
  const [sites] = useLoad(() => api.sites(), [api]);
  const [open, setOpen] = useState<KeyOpen>(null);
  const [message, setMessage] = useState<string | null>(null);
  const manage = useManage('manage API keys');
  const rows = keys.data ?? [];
  const siteNames = (ids: string[]) => (ids.length ? ids.map((id) => sites.data?.find((s) => s.id === id)?.name ?? id).join(', ') : 'All sites');
  const inactive = (k: ApiKey) => (k.status === 'active' ? null : `${k.name} is ${k.status}.`);

  return (
    <section className="card" aria-labelledby="keys-title">
      <div className="toolbar" style={{ justifyContent: 'space-between' }}>
        <h2 id="keys-title" className="card-title">API keys</h2>
        <Button variant="primary" size="sm" disabledReason={manage} onClick={() => { setOpen({ kind: 'new' }); setMessage(null); }}><PlusIcon /> New API key</Button>
      </div>
      {message ? <div style={{ padding: '12px 16px 0' }}><Notice kind="ok" action={<Button size="sm" onClick={() => setMessage(null)}>Dismiss</Button>}>{message}</Notice></div> : null}
      {keys.status === 'error' ? <div style={{ padding: 16 }}><Notice kind="error" action={<Button size="sm" onClick={reload}>Try again</Button>}>API keys didn't load: {keys.error.message}</Notice></div> : null}
      {keys.status === 'loading' && rows.length === 0 ? <p className="muted" role="status" style={{ padding: 16, margin: 0 }}>Loading API keys…</p> : null}
      {keys.status === 'ready' && rows.length === 0 ? <div className="empty"><strong>No API keys yet</strong><span>Create one for each system that connects, so you can revoke it on its own.</span></div> : null}
      {rows.length > 0 ? (
        <div className="table-scroll">
          <table className="data" style={{ minWidth: 900 }}>
            <thead><tr><th>Name</th><th>Key</th><th>Permissions</th><th>Sites</th><th>Status</th><th>Last used</th><th>Expires</th><th style={{ textAlign: 'right' }}>Actions</th></tr></thead>
            <tbody>
              {rows.map((k) => {
                const s = KEY_STATUS[k.status as ApiKeyStatus] ?? { label: k.status, kind: 'none' as const };
                return (
                  <tr key={k.id}>
                    <td><strong>{k.name}</strong><div className="muted" style={{ fontSize: 12.5 }}>by {k.createdByName}, {fmt(k.createdAt)}</div></td>
                    <td className="mono" style={{ whiteSpace: 'nowrap' }}>{k.hint}</td>
                    <td>{k.scopes.join(', ')}</td>
                    <td>{siteNames(k.siteIds)}</td>
                    <td><StatusPill kind={s.kind}>{s.label}</StatusPill>{k.revokedAt ? <div className="muted" style={{ fontSize: 12.5 }}>{fmt(k.revokedAt)}{k.revokedByName ? ` by ${k.revokedByName}` : ''}</div> : null}</td>
                    <td style={{ whiteSpace: 'nowrap' }}>{fmt(k.lastUsedAt)}</td>
                    <td style={{ whiteSpace: 'nowrap' }}>{k.expiresAt ? day.format(new Date(k.expiresAt)) : 'No expiry'}</td>
                    <td>
                      <div className="row-actions">
                        <Button size="sm" aria-label={`Rotate ${k.name}`} disabledReason={manage ?? inactive(k)} onClick={() => { setOpen({ kind: 'rotate', key: k }); setMessage(null); }}>Rotate</Button>
                        <Button size="sm" aria-label={`Revoke ${k.name}`} disabledReason={manage ?? (k.status === 'revoked' ? `${k.name} is already revoked.` : null)} onClick={() => { setOpen({ kind: 'revoke', key: k }); setMessage(null); }}>Revoke</Button>
                      </div>
                    </td>
                  </tr>
                );
              })}
            </tbody>
          </table>
        </div>
      ) : null}
      <details className="howto">
        <summary>How to use an API key</summary>
        <p>Send the key in the <span className="mono">Authorization</span> header of every request to the API:</p>
        <pre className="code">{`Authorization: ApiKey ik_…
GET ${window.location.origin}/api/assets/assets?pageSize=50`}</pre>
        <p>The base URL is your Inventra address followed by <span className="mono">/api/&lt;service&gt;</span>, e.g. <span className="mono">/api/assets</span>, <span className="mono">/api/workorders</span> or <span className="mono">/api/inventory</span>.
          A key can do only what its permissions allow, at its sites. Each key can make up to {API_KEY_RATE_PER_MINUTE} requests a minute; more get HTTP 429, so wait and retry.</p>
      </details>

      {open?.kind === 'new' ? (
        <ApiKeyDialog onClose={() => setOpen(null)} onCreated={(key, secret) => { setOpen({ kind: 'secret', key, secret, rotated: false }); reload(); }} />
      ) : null}
      {open?.kind === 'rotate' ? (
        <ConfirmDialog title={`Rotate ${open.key.name}?`} confirm="Rotate key" onClose={() => setOpen(null)}
          run={async () => { const r = await integration.rotateApiKey(open.key.id); setOpen({ kind: 'secret', key: r.apiKey, secret: r.key, rotated: true }); reload(); }}>
          A new key replaces the current one straight away. The old key stops working, so update the system that uses it.
        </ConfirmDialog>
      ) : null}
      {open?.kind === 'revoke' ? (
        <ConfirmDialog title={`Revoke ${open.key.name}?`} confirm="Revoke key" danger onClose={() => setOpen(null)}
          run={async () => { const k = await integration.revokeApiKey(open.key.id); setOpen(null); setMessage(`${k.name} is revoked. Requests with it are refused from now on.`); reload(); }}>
          Requests with this key are refused from now on. This can't be undone; create a new key if you need one again.
        </ConfirmDialog>
      ) : null}
      {open?.kind === 'secret' ? (
        <SecretDialog title={open.rotated ? `New key for ${open.key.name}` : `${open.key.name} is ready`} label="API key" value={open.secret}
          note={<>Send it as <span className="mono">Authorization: ApiKey {open.key.hint}</span>. You'll see only the last characters ({open.key.hint}) from now on.</>}
          onDone={() => { setOpen(null); setMessage(open.rotated ? `${open.key.name} was rotated.` : `${open.key.name} was created.`); }} />
      ) : null}
    </section>
  );
}

function ApiKeyDialog({ onClose, onCreated }: { onClose: () => void; onCreated: (key: ApiKey, secret: string) => void }) {
  const { integration } = useAssetApis();
  const api = useApi();
  const [scopes] = useLoad(() => integration.scopes(), [integration]);
  const [sites] = useLoad(() => api.sites(), [api]);
  const [form, setForm] = useState({ name: '', scopes: [] as string[], siteIds: [] as string[], expiresOn: '' });
  const [errors, setErrors] = useState<{ name?: string; scopes?: string; expiresAt?: string }>({});
  const [formError, setFormError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  const toggle = (list: string[], v: string, on: boolean) => (on ? [...list, v] : list.filter((x) => x !== v));

  async function submit(e: FormEvent) {
    e.preventDefault();
    const found: typeof errors = {};
    if (!form.name.trim()) found.name = 'Give the key a name that says what uses it, e.g. "ERP sync".';
    if (!form.scopes.length) found.scopes = 'Choose at least one permission.';
    setErrors(found);
    setFormError(null);
    if (Object.keys(found).length) return;
    setBusy(true);
    try {
      const r = await integration.createApiKey({ name: form.name.trim(), scopes: form.scopes, siteIds: form.siteIds, expiresAt: form.expiresOn ? `${form.expiresOn}T00:00:00Z` : null });
      onCreated(r.apiKey, r.key);
    } catch (err) {
      if (err instanceof ApiError && Object.keys(err.fieldErrors).length) setErrors({ name: err.field('name'), scopes: err.field('scopes'), expiresAt: err.field('expiresAt') });
      else setFormError(errorText(err, 'The key could not be created.'));
      setBusy(false);
    }
  }

  return (
    <Dialog title="New API key" onClose={onClose}>
      <form onSubmit={submit} noValidate className="stack-form" style={{ padding: 0 }}>
        {formError ? <Notice kind="error">{formError}</Notice> : null}
        <Field label="Name" required error={errors.name}>
          <input className="input" value={form.name} onChange={(e) => { setForm({ ...form, name: e.target.value }); setErrors({ ...errors, name: undefined }); }} />
        </Field>
        <fieldset className="check-group">
          <legend>Permissions</legend>
          <span className="field-hint">Give only what the system needs.</span>
          {errors.scopes ? <span className="field-error">{errors.scopes}</span> : null}
          {scopes.status === 'error' ? <Notice kind="error">Permissions didn't load: {scopes.error.message}</Notice> : null}
          {(scopes.data ?? []).map((s) => (
            <label key={s.key} className="check-row" style={{ padding: '2px 0' }}>
              <input type="checkbox" checked={form.scopes.includes(s.key)} onChange={(e) => { setForm({ ...form, scopes: toggle(form.scopes, s.key, e.target.checked) }); setErrors({ ...errors, scopes: undefined }); }} />
              <span>{s.label} <span className="muted mono" style={{ fontSize: 12 }}>{s.key}</span></span>
            </label>
          ))}
        </fieldset>
        <fieldset className="check-group">
          <legend>Sites</legend>
          <span className="field-hint">Leave all unticked for every site.</span>
          {(sites.data ?? []).filter((s) => s.isActive).map((s) => (
            <label key={s.id} className="check-row" style={{ padding: '2px 0' }}>
              <input type="checkbox" checked={form.siteIds.includes(s.id)} onChange={(e) => setForm({ ...form, siteIds: toggle(form.siteIds, s.id, e.target.checked) })} />
              {s.name}
            </label>
          ))}
        </fieldset>
        <Field label="Expires on" error={errors.expiresAt} hint="Optional. The key stops working at the start of this day (UTC).">
          <input className="input" type="date" value={form.expiresOn} onChange={(e) => { setForm({ ...form, expiresOn: e.target.value }); setErrors({ ...errors, expiresAt: undefined }); }} />
        </Field>
        <div className="dialog-actions">
          <Button onClick={onClose}>Cancel</Button>
          <Button type="submit" variant="primary" busy={busy}>{busy ? 'Creating…' : 'Create key'}</Button>
        </div>
      </form>
    </Dialog>
  );
}

// ---- Webhooks ----

type HookOpen = { kind: 'new' } | { kind: 'edit' | 'delete' | 'rotate'; hook: Webhook } | { kind: 'secret'; hook: Webhook; secret: string; rotated: boolean } | null;

const SIGNING = `X-Inventra-Signature: t=1764583200,v1=5d41402abc4b2a76…

expected = HMAC-SHA256(secret, "{t}.{raw request body}")  // hex
accept if expected == v1 and t is within 5 minutes of now`;

function WebhooksSection() {
  const { integration } = useAssetApis();
  const [hooks, reload] = useLoad(() => integration.webhooks(), [integration]);
  const [open, setOpen] = useState<HookOpen>(null);
  const [message, setMessage] = useState<{ kind: 'ok' | 'error'; text: string } | null>(null);
  const [busy, setBusy] = useState<string | null>(null);
  const manage = useManage('manage webhooks');
  const rows = hooks.data ?? [];

  const act = async (key: string, run: () => Promise<string>) => {
    setBusy(key);
    setMessage(null);
    try {
      setMessage({ kind: 'ok', text: await run() });
      reload();
    } catch (err) {
      setMessage({ kind: 'error', text: errorText(err, 'That did not work.') });
    } finally {
      setBusy(null);
    }
  };
  const turn = (h: Webhook) => act(`turn:${h.id}`, async () => {
    const next = await integration.updateWebhook(h.id, { name: h.name, url: h.url, events: h.events, active: !h.active });
    return next.active ? `${next.name} is on again.` : `${next.name} is turned off. Events aren't sent to it until you turn it back on.`;
  });
  const ping = (h: Webhook) => act(`ping:${h.id}`, async () => {
    await integration.ping(h.id);
    return `A ping is on its way to ${h.name}. See the result in its deliveries.`;
  });

  return (
    <section className="card" aria-labelledby="hooks-title">
      <div className="toolbar" style={{ justifyContent: 'space-between' }}>
        <h2 id="hooks-title" className="card-title">Webhooks</h2>
        <Button variant="primary" size="sm" disabledReason={manage} onClick={() => { setOpen({ kind: 'new' }); setMessage(null); }}><PlusIcon /> New webhook</Button>
      </div>
      {message ? <div style={{ padding: '12px 16px 0' }}><Notice kind={message.kind} action={<Button size="sm" onClick={() => setMessage(null)}>Dismiss</Button>}>{message.text}</Notice></div> : null}
      {hooks.status === 'error' ? <div style={{ padding: 16 }}><Notice kind="error" action={<Button size="sm" onClick={reload}>Try again</Button>}>Webhooks didn't load: {hooks.error.message}</Notice></div> : null}
      {hooks.status === 'loading' && rows.length === 0 ? <p className="muted" role="status" style={{ padding: 16, margin: 0 }}>Loading webhooks…</p> : null}
      {hooks.status === 'ready' && rows.length === 0 ? <div className="empty"><strong>No webhooks yet</strong><span>Add one to have Inventra call your system when assets, work orders or stock change.</span></div> : null}
      {rows.length > 0 ? (
        <div className="table-scroll">
          <table className="data" style={{ minWidth: 860 }}>
            <thead><tr><th>Webhook</th><th>Events</th><th>Status</th><th style={{ textAlign: 'right' }}>Actions</th></tr></thead>
            <tbody>
              {rows.map((h) => (
                <tr key={h.id}>
                  <td><strong>{h.name}</strong><div className="mono muted" style={{ fontSize: 12.5, overflowWrap: 'anywhere' }}>{h.url}</div></td>
                  <td className="mono" style={{ fontSize: 13 }}>{h.events.join(', ')}</td>
                  <td>
                    <StatusPill kind={h.active ? 'ok' : h.disabledReason ? 'fault' : 'none'}>{h.active ? 'On' : 'Off'}</StatusPill>
                    {h.disabledReason ? <div className="cell-error" style={{ color: 'var(--fault)' }}>{h.disabledReason}</div> : null}
                    {h.active && h.consecutiveFailures ? <div className="muted" style={{ fontSize: 12.5 }}>{h.consecutiveFailures} failed in a row</div> : null}
                  </td>
                  <td>
                    <div className="row-actions" style={{ flexWrap: 'wrap', justifyContent: 'flex-end' }}>
                      <Link className="btn btn-sm" to={`/settings/integrations/webhooks/${h.id}`} aria-label={`Deliveries of ${h.name}`}>Deliveries</Link>
                      <Button size="sm" aria-label={`Ping ${h.name}`} busy={busy === `ping:${h.id}`} disabledReason={manage ?? (h.active ? null : `${h.name} is off. Turn it on to send a ping.`)} onClick={() => void ping(h)}>Ping</Button>
                      <Button size="sm" aria-label={`${h.active ? 'Turn off' : 'Turn on'} ${h.name}`} busy={busy === `turn:${h.id}`} disabledReason={manage} onClick={() => void turn(h)}>{h.active ? 'Turn off' : 'Turn on'}</Button>
                      <Button size="sm" aria-label={`Edit ${h.name}`} disabledReason={manage} onClick={() => { setOpen({ kind: 'edit', hook: h }); setMessage(null); }}>Edit</Button>
                      <Button size="sm" aria-label={`New secret for ${h.name}`} disabledReason={manage} onClick={() => { setOpen({ kind: 'rotate', hook: h }); setMessage(null); }}>New secret</Button>
                      <Button size="sm" aria-label={`Delete ${h.name}`} disabledReason={manage} onClick={() => { setOpen({ kind: 'delete', hook: h }); setMessage(null); }}>Delete</Button>
                    </div>
                  </td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      ) : null}
      <details className="howto">
        <summary>How to check that a webhook came from Inventra</summary>
        <p>Every delivery is a POST with a JSON body and a signature header. Compute the HMAC with the webhook's secret and compare it with <span className="mono">v1</span>:</p>
        <pre className="code">{SIGNING}</pre>
        <p>Answer with any 2xx status within 10 seconds. Failed deliveries are retried after 1 minute, 5 minutes, 30 minutes, 2 hours and 6 hours; a webhook that keeps failing is turned off, and you can resend from its deliveries.</p>
      </details>

      {open?.kind === 'new' || open?.kind === 'edit' ? (
        <WebhookDialog hook={open.kind === 'edit' ? open.hook : null} onClose={() => setOpen(null)}
          onCreated={(hook, secret) => { setOpen({ kind: 'secret', hook, secret, rotated: false }); reload(); }}
          onSaved={(hook) => { setOpen(null); setMessage({ kind: 'ok', text: `${hook.name} is saved.` }); reload(); }} />
      ) : null}
      {open?.kind === 'rotate' ? (
        <ConfirmDialog title={`New signing secret for ${open.hook.name}?`} confirm="Make a new secret" onClose={() => setOpen(null)}
          run={async () => { const r = await integration.rotateSecret(open.hook.id); setOpen({ kind: 'secret', hook: r.webhook, secret: r.secret, rotated: true }); }}>
          Deliveries are signed with the new secret straight away, so update your receiver at the same time.
        </ConfirmDialog>
      ) : null}
      {open?.kind === 'delete' ? (
        <ConfirmDialog title={`Delete ${open.hook.name}?`} confirm="Delete webhook" danger onClose={() => setOpen(null)}
          run={async () => { await integration.deleteWebhook(open.hook.id); setOpen(null); setMessage({ kind: 'ok', text: `${open.hook.name} was deleted.` }); reload(); }}>
          Events stop being sent to {open.hook.url}, and its delivery log is removed.
        </ConfirmDialog>
      ) : null}
      {open?.kind === 'secret' ? (
        <SecretDialog title={open.rotated ? `New secret for ${open.hook.name}` : `${open.hook.name} is ready`} label="Signing secret" value={open.secret}
          note="Your receiver uses it to check the X-Inventra-Signature header on each delivery."
          onDone={() => { setOpen(null); setMessage({ kind: 'ok', text: open.rotated ? `${open.hook.name} has a new secret.` : `${open.hook.name} was added.` }); }} />
      ) : null}
    </section>
  );
}

function WebhookDialog({ hook, onClose, onCreated, onSaved }: {
  hook: Webhook | null; onClose: () => void; onCreated: (h: Webhook, secret: string) => void; onSaved: (h: Webhook) => void;
}) {
  const { integration } = useAssetApis();
  const [events] = useLoad(() => integration.events(), [integration]);
  const [form, setForm] = useState<WebhookInput>({ name: hook?.name ?? '', url: hook?.url ?? 'https://', events: hook?.events ?? [], active: hook?.active ?? true });
  const [errors, setErrors] = useState<{ name?: string; url?: string; events?: string }>({});
  const [formError, setFormError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  const groups = eventGroups(events.data ?? []);
  const setEvents = (next: string[]) => { setForm({ ...form, events: next }); setErrors({ ...errors, events: undefined }); };

  async function submit(e: FormEvent) {
    e.preventDefault();
    const found: typeof errors = {};
    if (!form.name.trim()) found.name = 'Give the webhook a name, e.g. "ERP".';
    if (!/^https:\/\/[^/\s]+\.[^\s]+/.test(form.url.trim())) found.url = 'Enter the full https:// address, e.g. https://example.com/hooks/inventra.';
    if (!form.events.length) found.events = 'Choose at least one event.';
    setErrors(found);
    setFormError(null);
    if (Object.keys(found).length) return;
    setBusy(true);
    const body = { ...form, name: form.name.trim(), url: form.url.trim() };
    try {
      if (hook) onSaved(await integration.updateWebhook(hook.id, body));
      else {
        const r = await integration.createWebhook(body);
        onCreated(r.webhook, r.secret);
      }
    } catch (err) {
      if (err instanceof ApiError && Object.keys(err.fieldErrors).length) setErrors({ name: err.field('name'), url: err.field('url'), events: err.field('events') });
      else setFormError(errorText(err, 'The webhook could not be saved.'));
      setBusy(false);
    }
  }

  return (
    <Dialog title={hook ? `Edit ${hook.name}` : 'New webhook'} onClose={onClose}>
      <form onSubmit={submit} noValidate className="stack-form" style={{ padding: 0 }}>
        {formError ? <Notice kind="error">{formError}</Notice> : null}
        <Field label="Name" required error={errors.name}>
          <input className="input" value={form.name} onChange={(e) => { setForm({ ...form, name: e.target.value }); setErrors({ ...errors, name: undefined }); }} />
        </Field>
        <Field label="URL" required error={errors.url} hint="Inventra POSTs each event here.">
          <input className="input mono" inputMode="url" value={form.url} onChange={(e) => { setForm({ ...form, url: e.target.value }); setErrors({ ...errors, url: undefined }); }} />
        </Field>
        <fieldset className="check-group">
          <legend>Events</legend>
          {errors.events ? <span className="field-error">{errors.events}</span> : null}
          {events.status === 'error' ? <Notice kind="error">Events didn't load: {events.error.message}</Notice> : null}
          {groups.map((g) => {
            const all = `${g.prefix}.*`;
            const whole = form.events.includes(all);
            return (
              <div key={g.prefix} className="event-group">
                <label className="check-row" style={{ padding: '2px 0', fontWeight: 600 }}>
                  <input type="checkbox" checked={whole}
                    onChange={(e) => setEvents(e.target.checked ? [...form.events.filter((x) => !x.startsWith(`${g.prefix}.`)), all] : form.events.filter((x) => x !== all))} />
                  All {g.prefix.replace(/_/g, ' ')} events <span className="muted mono" style={{ fontSize: 12, fontWeight: 400 }}>{all}</span>
                </label>
                {g.events.map((ev) => (
                  <label key={ev} className="check-row event-row" style={{ padding: '2px 0' }}>
                    <input type="checkbox" disabled={whole} checked={covers(form.events, ev)}
                      onChange={(e) => setEvents(e.target.checked ? [...form.events, ev] : form.events.filter((x) => x !== ev))} />
                    <span className="mono" style={{ fontSize: 13 }}>{ev}</span>
                  </label>
                ))}
              </div>
            );
          })}
          <span className="field-hint">"All" also covers events of that kind added later.</span>
        </fieldset>
        {hook ? (
          <label className="check-row" style={{ padding: 0 }}>
            <input type="checkbox" checked={form.active} onChange={(e) => setForm({ ...form, active: e.target.checked })} /> On (events are sent)
          </label>
        ) : null}
        <div className="dialog-actions">
          <Button onClick={onClose}>Cancel</Button>
          <Button type="submit" variant="primary" busy={busy}>{busy ? 'Saving…' : hook ? 'Save webhook' : 'Add webhook'}</Button>
        </div>
      </form>
    </Dialog>
  );
}

// ---- Delivery log ----

const PAGE = 25;

/** Settings › Integrations › a webhook's deliveries, with the payload and Resend. */
export function WebhookDeliveriesPage() {
  const { id = '' } = useParams();
  const { integration } = useAssetApis();
  const [page, setPage] = useState(1);
  const [hooks, reloadHooks] = useLoad(() => integration.webhooks(), [integration]);
  const [log, reload] = useLoad(() => integration.deliveries(id, page, PAGE), [integration, id, page]);
  const [openId, setOpenId] = useState<string | null>(null);
  const [busy, setBusy] = useState<string | null>(null);
  const [message, setMessage] = useState<{ kind: 'ok' | 'error'; text: string } | null>(null);
  const manage = useManage('resend deliveries');
  const hook = hooks.data?.find((h) => h.id === id);
  const rows = log.data?.items ?? [];
  const total = log.data?.total ?? 0;
  const offReason = hook && !hook.active ? `${hook.name} is off. Turn it on in Integrations to resend.` : null;

  const run = async (key: string, f: () => Promise<Delivery>, text: string) => {
    setBusy(key);
    setMessage(null);
    try {
      await f();
      setMessage({ kind: 'ok', text });
      reload();
    } catch (err) {
      setMessage({ kind: 'error', text: errorText(err, 'That did not work.') });
    } finally {
      setBusy(null);
    }
  };

  return (
    <NeedsPermission>
      <div className="page">
        <div className="page-head">
          <div style={{ flexGrow: 1 }}>
            <div className="eyebrow"><Link to="/settings/integrations">Integrations</Link> · Deliveries</div>
            <h1>{hook?.name ?? 'Webhook deliveries'}</h1>
            {hook ? <p className="muted mono" style={{ margin: '4px 0 0', fontSize: 13 }}>{hook.url}</p> : null}
          </div>
          {hook ? <Button busy={busy === 'ping'} disabledReason={manage ?? (hook.active ? null : `${hook.name} is off. Turn it on to send a ping.`)}
            onClick={() => void run('ping', () => integration.ping(hook.id), `A ping is on its way to ${hook.name}.`)}>Send a ping</Button> : null}
        </div>
        {hooks.status === 'error' ? <Notice kind="error" action={<Button size="sm" onClick={reloadHooks}>Try again</Button>}>The webhook didn't load: {hooks.error.message}</Notice> : null}
        {hooks.status === 'ready' && !hook ? <Notice kind="warn">This webhook no longer exists. <Link to="/settings/integrations">Back to Integrations</Link></Notice> : null}
        {hook?.disabledReason ? <Notice kind="warn">{hook.disabledReason}</Notice> : null}
        {message ? <Notice kind={message.kind} action={<Button size="sm" onClick={() => setMessage(null)}>Dismiss</Button>}>{message.text}</Notice> : null}

        <section className="card" aria-label="Deliveries">
          {log.status === 'error' ? <div style={{ padding: 16 }}><Notice kind="error" action={<Button size="sm" onClick={reload}>Try again</Button>}>Deliveries didn't load: {log.error.message}</Notice></div> : null}
          {log.status === 'loading' && rows.length === 0 ? <p className="muted" role="status" style={{ padding: 16, margin: 0 }}>Loading deliveries…</p> : null}
          {log.status === 'ready' && rows.length === 0 ? <div className="empty"><strong>Nothing sent yet</strong><span>Deliveries appear here when one of its events happens. Send a ping to try it.</span></div> : null}
          {rows.length > 0 ? (
            <div className="table-scroll">
              <table className="data" style={{ minWidth: 820 }}>
                <thead><tr><th>Event</th><th>Status</th><th className="num">Attempts</th><th>Last answer</th><th>Created</th><th style={{ textAlign: 'right' }}>Actions</th></tr></thead>
                {rows.map((d) => {
                  const s = DELIVERY_STATUS[d.status as DeliveryStatus] ?? { label: d.status, kind: 'none' as const };
                  const shown = openId === d.id;
                  return (
                    <tbody key={d.id}>
                      <tr>
                        <td className="mono" style={{ fontSize: 13 }}>{d.event}{d.resendOf ? <div className="muted" style={{ fontSize: 12 }}>Resent</div> : null}</td>
                        <td><StatusPill kind={s.kind}>{s.label}</StatusPill></td>
                        <td className="num mono">{d.attempts}</td>
                        <td>
                          {d.lastStatusCode ? <span className="mono">HTTP {d.lastStatusCode}</span> : null}
                          {d.lastError ? <div className="muted" style={{ fontSize: 12.5 }}>{d.lastError}</div> : null}
                          {!d.lastStatusCode && !d.lastError ? <span className="muted">—</span> : null}
                        </td>
                        <td style={{ whiteSpace: 'nowrap' }}>{fmt(d.createdAt)}{d.deliveredAt ? <div className="muted" style={{ fontSize: 12.5 }}>delivered {fmt(d.deliveredAt)}</div> : null}</td>
                        <td>
                          <div className="row-actions">
                            <Button size="sm" aria-expanded={shown} aria-label={`${shown ? 'Hide' : 'Show'} the payload of ${d.event}`} onClick={() => setOpenId(shown ? null : d.id)}>{shown ? 'Hide payload' : 'Payload'}</Button>
                            <Button size="sm" aria-label={`Resend ${d.event}`} busy={busy === d.id} disabledReason={manage ?? offReason}
                              onClick={() => void run(d.id, () => integration.resend(id, d.id), `${d.event} is queued to send again.`)}>Resend</Button>
                          </div>
                        </td>
                      </tr>
                      {shown ? (
                        <tr><td colSpan={6}><pre className="code" aria-label={`Payload of ${d.event}`}>{pretty(d.payload)}</pre></td></tr>
                      ) : null}
                    </tbody>
                  );
                })}
              </table>
            </div>
          ) : null}
          {total > 0 ? (
            <div className="pager">
              <span className="muted" role="status">{(page - 1) * PAGE + 1}–{Math.min(total, page * PAGE)} of {total.toLocaleString('en-US')} deliveries</span>
              <Button size="sm" disabledReason={page <= 1 ? 'This is the first page.' : null} onClick={() => setPage(page - 1)}>Previous</Button>
              <Button size="sm" disabledReason={page * PAGE >= total ? 'This is the last page.' : null} onClick={() => setPage(page + 1)}>Next</Button>
            </div>
          ) : null}
        </section>
      </div>
    </NeedsPermission>
  );
}

function pretty(payload: string): string {
  try {
    return JSON.stringify(JSON.parse(payload), null, 2);
  } catch {
    return payload;
  }
}
