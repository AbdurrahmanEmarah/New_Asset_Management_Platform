import { useState, type FormEvent } from 'react';
import { ApiError } from '../../../../shared/api/http';
import { errorText } from '../../../../shared/errors';
import { useLoad } from '../../../../shared/hooks';
import { Button, Dialog, Field, Notice, StatusPill, type StatusKind } from '../../../../shared/ui';
import { useApi } from '../api/context';
import type { Invoice, InvoiceFilter, InvoiceInput, InvoiceStatus } from '../api/tenancy';
import { useMe } from '../me';

export const BILLING_PAGE_ONLY = 'Only the Platform Owner and Billing can see invoices.';
const CURRENCIES = ['AED', 'SAR', 'USD', 'EUR', 'GBP'];
const day = new Intl.DateTimeFormat('en-GB', { day: 'numeric', month: 'short', year: 'numeric', timeZone: 'UTC' });
const fmtDay = (iso: string | null) => (iso ? day.format(new Date(iso.length === 10 ? `${iso}T00:00:00Z` : iso)) : '–');
const STATUS: Record<InvoiceStatus, { label: string; kind: StatusKind }> = {
  draft: { label: 'Draft', kind: 'none' },
  sent: { label: 'Sent', kind: 'info' },
  paid: { label: 'Paid', kind: 'ok' },
};

/** "AED 4,500.00", with the currency's own symbol where the browser knows it. */
export function money(amount: number, currency: string): string {
  try {
    return new Intl.NumberFormat('en-US', { style: 'currency', currency, currencyDisplay: 'code', minimumFractionDigits: 2, maximumFractionDigits: 2 }).format(amount).replace(/\u00a0/g, ' ');
  } catch {
    return `${currency} ${amount.toFixed(2)}`;
  }
}

type Open = { kind: 'new' } | { kind: 'edit' | 'paid' | 'delete'; invoice: Invoice } | null;

/** Billing: invoices entered by hand (no payment provider yet): draft → sent → paid. */
export function BillingPage() {
  const api = useApi();
  const me = useMe();
  const [clientId, setClientId] = useState('');
  const [status, setStatus] = useState<InvoiceFilter | ''>('');
  const [clients] = useLoad(() => (me.canManageBilling ? api.listClients('all', '') : Promise.resolve([])), [api, me.canManageBilling]);
  const [list, reload] = useLoad(() => (me.canManageBilling ? api.invoices(clientId || null, status || null) : Promise.resolve([])), [api, clientId, status, me.canManageBilling]);
  const [open, setOpen] = useState<Open>(null);
  const [busy, setBusy] = useState<string | null>(null);
  const [message, setMessage] = useState<{ kind: 'ok' | 'error'; text: string } | null>(null);
  const rows = list.data ?? [];

  if (!me.canManageBilling) return <div className="page"><h1>Billing</h1><Notice kind="info">{BILLING_PAGE_ONLY}</Notice></div>;

  const send = async (i: Invoice) => {
    setBusy(i.id);
    setMessage(null);
    try {
      await api.sendInvoice(i.id);
      setMessage({ kind: 'ok', text: `Invoice ${i.number} is marked as sent.` });
      reload();
    } catch (err) {
      setMessage({ kind: 'error', text: errorText(err, 'The invoice could not be marked as sent.') });
    } finally {
      setBusy(null);
    }
  };
  const draftOnly = (i: Invoice, what: string) => (i.status === 'draft' ? null : `Invoice ${i.number} has been sent, so it can't be ${what}.`);

  return (
    <div className="page">
      <div className="page-head">
        <div style={{ flexGrow: 1 }}>
          <div className="eyebrow">Business · Billing</div>
          <h1>Billing</h1>
          <p className="muted" style={{ margin: '4px 0 0' }}>Invoices you've raised to clients. Payments are recorded by hand until a payment provider is connected.</p>
        </div>
        <Button variant="primary" onClick={() => { setOpen({ kind: 'new' }); setMessage(null); }}>New invoice</Button>
      </div>
      {message ? <Notice kind={message.kind} action={<Button size="sm" onClick={() => setMessage(null)}>Dismiss</Button>}>{message.text}</Notice> : null}
      <section className="card" aria-label="Invoices">
        <div className="toolbar">
          <label className="inline-field">Client
            <select className="input" value={clientId} onChange={(e) => setClientId(e.target.value)}>
              <option value="">All clients</option>
              {(clients.data ?? []).map((c) => <option key={c.id} value={c.id}>{c.name}</option>)}
            </select>
          </label>
          <label className="inline-field">Status
            <select className="input" value={status} onChange={(e) => setStatus(e.target.value as InvoiceFilter | '')}>
              <option value="">All</option>
              <option value="draft">Draft</option>
              <option value="sent">Sent</option>
              <option value="overdue">Overdue</option>
              <option value="paid">Paid</option>
            </select>
          </label>
        </div>
        {list.status === 'error' ? <div style={{ padding: 16 }}><Notice kind="error" action={<Button size="sm" onClick={reload}>Try again</Button>}>Invoices didn't load: {list.error.message}</Notice></div> : null}
        {list.status === 'loading' && rows.length === 0 ? <p className="muted" role="status" style={{ padding: 16, margin: 0 }}>Loading invoices…</p> : null}
        {list.status === 'ready' && rows.length === 0 ? <div className="empty"><strong>No invoices match</strong><span>{clientId || status ? 'Try other filters.' : 'Raise the first invoice with New invoice.'}</span></div> : null}
        {rows.length > 0 ? (
          <div className="table-scroll">
            <table className="data" style={{ minWidth: 900 }}>
              <thead><tr><th>Invoice</th><th>Client</th><th>Period</th><th style={{ textAlign: 'right' }}>Amount</th><th>Due</th><th>Status</th><th style={{ textAlign: 'right' }}>Actions</th></tr></thead>
              <tbody>
                {rows.map((i) => {
                  const st = STATUS[i.status as InvoiceStatus] ?? { label: i.status, kind: 'none' as const };
                  return (
                    <tr key={i.id}>
                      <td><strong className="mono">{i.number}</strong>{i.note ? <div className="muted" style={{ fontSize: 13 }}>{i.note}</div> : null}</td>
                      <td>{i.clientName}</td>
                      <td style={{ whiteSpace: 'nowrap' }}>{fmtDay(i.periodStart)} – {fmtDay(i.periodEnd)}</td>
                      <td className="mono" style={{ textAlign: 'right', whiteSpace: 'nowrap' }}>{money(i.amount, i.currency)}</td>
                      <td style={{ whiteSpace: 'nowrap' }}>{fmtDay(i.dueOn)}</td>
                      <td>
                        <StatusPill kind={st.kind}>{st.label}</StatusPill> {i.overdue ? <StatusPill kind="fault">Overdue</StatusPill> : null}
                        {i.paidAt ? <div className="muted" style={{ fontSize: 12.5 }}>{fmtDay(i.paidAt)}{i.paymentReference ? ` · ${i.paymentReference}` : ''}</div> : null}
                      </td>
                      <td>
                        <div className="row-actions" style={{ flexWrap: 'wrap', justifyContent: 'flex-end' }}>
                          <Button size="sm" aria-label={`Edit ${i.number}`} disabledReason={draftOnly(i, 'changed')} onClick={() => { setOpen({ kind: 'edit', invoice: i }); setMessage(null); }}>Edit</Button>
                          <Button size="sm" aria-label={`Send ${i.number}`} busy={busy === i.id} disabledReason={i.status === 'draft' ? null : `Invoice ${i.number} is already marked as sent.`} onClick={() => void send(i)}>Mark sent</Button>
                          <Button size="sm" aria-label={`Mark ${i.number} paid`} disabledReason={i.status === 'sent' ? null : i.status === 'paid' ? `Invoice ${i.number} is already paid.` : `Invoice ${i.number} is still a draft. Mark it as sent first.`}
                            onClick={() => { setOpen({ kind: 'paid', invoice: i }); setMessage(null); }}>Mark paid</Button>
                          <Button size="sm" aria-label={`Delete ${i.number}`} disabledReason={draftOnly(i, 'deleted; it stays on record')} onClick={() => { setOpen({ kind: 'delete', invoice: i }); setMessage(null); }}>Delete</Button>
                        </div>
                      </td>
                    </tr>
                  );
                })}
              </tbody>
            </table>
          </div>
        ) : null}
      </section>

      {open?.kind === 'new' || open?.kind === 'edit' ? (
        <InvoiceDialog invoice={open.kind === 'edit' ? open.invoice : null} clients={clients.data ?? []} onClose={() => setOpen(null)}
          onSaved={(i, created) => { setOpen(null); setMessage({ kind: 'ok', text: created ? `Invoice ${i.number} is saved as a draft.` : `Invoice ${i.number} is saved.` }); reload(); }} />
      ) : null}
      {open?.kind === 'paid' ? <PaidDialog invoice={open.invoice} onClose={() => setOpen(null)} onDone={(i) => { setOpen(null); setMessage({ kind: 'ok', text: `Invoice ${i.number} is paid.` }); reload(); }} /> : null}
      {open?.kind === 'delete' ? (
        <Dialog title={`Delete invoice ${open.invoice.number}?`} onClose={() => setOpen(null)}>
          <DeleteBody invoice={open.invoice} onClose={() => setOpen(null)} onDone={() => { setOpen(null); setMessage({ kind: 'ok', text: `Invoice ${open.invoice.number} was deleted.` }); reload(); }} />
        </Dialog>
      ) : null}
    </div>
  );
}

function DeleteBody({ invoice, onClose, onDone }: { invoice: Invoice; onClose: () => void; onDone: () => void }) {
  const api = useApi();
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  return (
    <div style={{ display: 'flex', flexDirection: 'column', gap: 16 }}>
      {error ? <Notice kind="error">{error}</Notice> : null}
      <p style={{ margin: 0 }}>The draft is removed. It was never sent, so the client hasn't seen it.</p>
      <div className="dialog-actions">
        <Button onClick={onClose}>Cancel</Button>
        <Button variant="danger" busy={busy} onClick={() => {
          setBusy(true);
          setError(null);
          api.deleteInvoice(invoice.id).then(onDone, (err: unknown) => { setError(errorText(err, 'The invoice could not be deleted.')); setBusy(false); });
        }}>Delete draft</Button>
      </div>
    </div>
  );
}

type Errors = Partial<Record<keyof InvoiceInput, string>>;

function InvoiceDialog({ invoice, clients, onClose, onSaved }: { invoice: Invoice | null; clients: { id: string; name: string }[]; onClose: () => void; onSaved: (i: Invoice, created: boolean) => void }) {
  const api = useApi();
  const [form, setForm] = useState({
    clientId: invoice?.clientId ?? '', number: invoice?.number ?? '', periodStart: invoice?.periodStart ?? '', periodEnd: invoice?.periodEnd ?? '',
    amount: invoice ? invoice.amount.toFixed(2) : '', currency: invoice?.currency ?? 'AED', dueOn: invoice?.dueOn ?? '', note: invoice?.note ?? '',
  });
  const [errors, setErrors] = useState<Errors>({});
  const [formError, setFormError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  const set = (k: keyof typeof form, v: string) => { setForm({ ...form, [k]: v }); setErrors({ ...errors, [k]: undefined }); };

  async function submit(e: FormEvent) {
    e.preventDefault();
    const found: Errors = {};
    if (!form.clientId) found.clientId = 'Choose the client.';
    if (!form.number.trim()) found.number = 'Give the invoice a number, e.g. INV-2026-012.';
    if (!form.periodStart) found.periodStart = 'Choose the first day the invoice covers.';
    if (!form.periodEnd) found.periodEnd = 'Choose the last day the invoice covers.';
    else if (form.periodStart && form.periodEnd < form.periodStart) found.periodEnd = 'The period must end on or after its start.';
    if (!/^\d+(\.\d{1,2})?$/.test(form.amount.trim())) found.amount = 'Enter an amount with up to 2 decimals, e.g. 4500.00.';
    if (!/^[A-Z]{3}$/.test(form.currency)) found.currency = 'Use a 3-letter currency code, e.g. AED.';
    setErrors(found);
    setFormError(null);
    if (Object.keys(found).length) return;
    setBusy(true);
    const body: InvoiceInput = { clientId: form.clientId, number: form.number.trim(), periodStart: form.periodStart, periodEnd: form.periodEnd, amount: Number(form.amount), currency: form.currency, dueOn: form.dueOn || null, note: form.note.trim() || null };
    try {
      onSaved(invoice ? await api.updateInvoice(invoice.id, body) : await api.createInvoice(body), !invoice);
    } catch (err) {
      if (err instanceof ApiError && Object.keys(err.fieldErrors).length) {
        setErrors(Object.fromEntries((['clientId', 'number', 'periodStart', 'periodEnd', 'amount', 'currency', 'dueOn', 'note'] as const).map((k) => [k, err.field(k)])));
      } else setFormError(errorText(err, 'The invoice could not be saved.'));
      setBusy(false);
    }
  }

  return (
    <Dialog title={invoice ? `Edit ${invoice.number}` : 'New invoice'} onClose={onClose}>
      <form onSubmit={submit} noValidate style={{ display: 'flex', flexDirection: 'column', gap: 14 }}>
        {formError ? <Notice kind="error">{formError}</Notice> : null}
        <div style={{ display: 'flex', gap: 12, flexWrap: 'wrap' }}>
          <Field label="Client" required error={errors.clientId} style={{ flex: '2 1 220px' }}>
            <select className="input" value={form.clientId} onChange={(e) => set('clientId', e.target.value)}>
              <option value="">Choose a client</option>
              {clients.map((c) => <option key={c.id} value={c.id}>{c.name}</option>)}
            </select>
          </Field>
          <Field label="Number" required error={errors.number} style={{ flex: '1 1 160px' }}>
            <input className="input mono" value={form.number} onChange={(e) => set('number', e.target.value.toUpperCase())} />
          </Field>
        </div>
        <div style={{ display: 'flex', gap: 12, flexWrap: 'wrap' }}>
          <Field label="Period from" required error={errors.periodStart} style={{ flex: '1 1 160px' }}>
            <input className="input" type="date" value={form.periodStart} onChange={(e) => set('periodStart', e.target.value)} />
          </Field>
          <Field label="Period to" required error={errors.periodEnd} style={{ flex: '1 1 160px' }}>
            <input className="input" type="date" value={form.periodEnd} onChange={(e) => set('periodEnd', e.target.value)} />
          </Field>
        </div>
        <div style={{ display: 'flex', gap: 12, flexWrap: 'wrap' }}>
          <Field label="Amount" required error={errors.amount} style={{ flex: '2 1 160px' }}>
            <input className="input mono" inputMode="decimal" value={form.amount} onChange={(e) => set('amount', e.target.value)}
              onBlur={() => { if (/^\d+(\.\d{1,2})?$/.test(form.amount.trim())) set('amount', Number(form.amount).toFixed(2)); }} />
          </Field>
          <Field label="Currency" required error={errors.currency} style={{ flex: '1 1 100px' }}>
            <select className="input" value={form.currency} onChange={(e) => set('currency', e.target.value)}>
              {[...new Set([...CURRENCIES, form.currency])].map((c) => <option key={c} value={c}>{c}</option>)}
            </select>
          </Field>
          <Field label="Due on" error={errors.dueOn} style={{ flex: '1 1 160px' }}>
            <input className="input" type="date" value={form.dueOn} onChange={(e) => set('dueOn', e.target.value)} />
          </Field>
        </div>
        <Field label="Note" error={errors.note}>
          <input className="input" value={form.note} onChange={(e) => set('note', e.target.value)} />
        </Field>
        <div className="dialog-actions">
          <Button onClick={onClose}>Cancel</Button>
          <Button type="submit" variant="primary" busy={busy}>{busy ? 'Saving…' : invoice ? 'Save invoice' : 'Save draft'}</Button>
        </div>
      </form>
    </Dialog>
  );
}

function PaidDialog({ invoice, onClose, onDone }: { invoice: Invoice; onClose: () => void; onDone: (i: Invoice) => void }) {
  const api = useApi();
  const [paidOn, setPaidOn] = useState(new Date().toISOString().slice(0, 10));
  const [reference, setReference] = useState('');
  const [errors, setErrors] = useState<{ paidAt?: string; reference?: string }>({});
  const [formError, setFormError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  async function submit(e: FormEvent) {
    e.preventDefault();
    if (!paidOn) return setErrors({ paidAt: 'Choose the day the payment arrived.' });
    setBusy(true);
    setFormError(null);
    try {
      onDone(await api.markInvoicePaid(invoice.id, `${paidOn}T00:00:00Z`, reference.trim() || null));
    } catch (err) {
      if (err instanceof ApiError && Object.keys(err.fieldErrors).length) setErrors({ paidAt: err.field('paidAt'), reference: err.field('reference') });
      else setFormError(errorText(err, 'The payment could not be recorded.'));
      setBusy(false);
    }
  }
  return (
    <Dialog title={`Mark ${invoice.number} paid`} onClose={onClose}>
      <form onSubmit={submit} noValidate style={{ display: 'flex', flexDirection: 'column', gap: 14 }}>
        {formError ? <Notice kind="error">{formError}</Notice> : null}
        <p style={{ margin: 0 }}>{money(invoice.amount, invoice.currency)} from {invoice.clientName}.</p>
        <Field label="Paid on" required error={errors.paidAt}>
          <input className="input" type="date" value={paidOn} onChange={(e) => { setPaidOn(e.target.value); setErrors({}); }} />
        </Field>
        <Field label="Payment reference" error={errors.reference} hint="Optional, e.g. the bank transfer number.">
          <input className="input mono" value={reference} onChange={(e) => setReference(e.target.value)} />
        </Field>
        <div className="dialog-actions">
          <Button onClick={onClose}>Cancel</Button>
          <Button type="submit" variant="primary" busy={busy}>{busy ? 'Saving…' : 'Mark paid'}</Button>
        </div>
      </form>
    </Dialog>
  );
}
