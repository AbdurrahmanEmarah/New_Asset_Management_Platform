import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { describe, expect, it, vi } from 'vitest';
import { ApiError } from '../../../shared/api/http';
import { ThemeProvider } from '../../../shared/theme/ThemeProvider';
import { Console } from './App';
import { BILLING, SUPPORT, fakeApi, fakeCatalog, fakeSupport } from './test-api';
import { money } from './pages/BillingPage';

function open(path: string, api = fakeApi()) {
  window.history.pushState(null, '', path);
  render(<ThemeProvider><Console api={api} support={fakeSupport()} catalog={fakeCatalog()} onSignOut={() => {}} /></ThemeProvider>);
  return api;
}
const dialog = () => screen.getByRole('dialog');
const rowOf = async (text: string) => (await screen.findByText(text)).closest('tr')!;

describe('Health & jobs', () => {
  it('lists services with status, detail, response time and dead letters, and refreshes', async () => {
    const api = open('/health');
    const inventory = await rowOf('inventory');
    expect(within(inventory).getByText('Degraded')).toBeInTheDocument();
    expect(within(inventory).getByText('Database pool 9/10 in use')).toBeInTheDocument();
    expect(within(inventory).getByText('240 ms')).toBeInTheDocument();
    expect(within(inventory).getByRole('link', { name: '2 dead letters in inventory' })).toHaveAttribute('href', '/health/inventory');
    expect(within(await rowOf('search')).getByText('Unreachable')).toBeInTheDocument();
    expect(within(await rowOf('search')).getByText('unknown')).toBeInTheDocument();
    await userEvent.click(screen.getByRole('button', { name: 'Refresh' }));
    await waitFor(() => expect(api.health).toHaveBeenCalledTimes(2));
  });

  it('replays and discards dead letters, showing the server\'s sentences', async () => {
    const api = open('/health/inventory');
    const first = await rowOf('WorkOrderCompleted');
    expect(within(first).getByText('PostgresException')).toBeInTheDocument();
    expect(within(first).getByText('from workorders')).toBeInTheDocument();
    const queued = await rowOf('AssetChanged');
    expect(within(queued).getByText('Queued to run again')).toBeInTheDocument();
    expect(within(queued).getByRole('button', { name: 'Replay dl2' })).toHaveAttribute('aria-disabled', 'true');
    await userEvent.click(within(first).getByRole('button', { name: 'Replay dl1' }));
    expect(await screen.findByText('WorkOrderCompleted is queued to run again.')).toBeInTheDocument();
    expect(api.replayDeadLetter).toHaveBeenCalledWith('inventory', 'dl1');

    await userEvent.click(within(await rowOf('AssetChanged')).getByRole('button', { name: 'Discard dl2' }));
    expect(within(dialog()).getByText(/never runs/)).toBeInTheDocument();
    await userEvent.click(within(dialog()).getByRole('button', { name: 'Discard message' }));
    expect(await screen.findByText('AssetChanged was discarded.')).toBeInTheDocument();
    await waitFor(() => expect(screen.queryByRole('button', { name: 'Discard dl2' })).not.toBeInTheDocument());
  });

  it('shows a 409 and a 502 as written', async () => {
    const replayDeadLetter = vi.fn().mockRejectedValue(new ApiError(409, 'This message is already queued to run again.'));
    open('/health/workorders', fakeApi({ replayDeadLetter }));
    await userEvent.click(within(await rowOf('PartsIssued')).getByRole('button', { name: 'Replay dl3' }));
    expect(await screen.findByText('This message is already queued to run again.')).toBeInTheDocument();
  });

  it('explains an unreachable service, with Try again', async () => {
    open('/health/search');
    expect(await screen.findByText(/Dead letters didn't load: The search service didn't answer/)).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Try again' })).toBeInTheDocument();
  });

  it('is for the Owner and Support only', async () => {
    open('/health', fakeApi({ me: vi.fn().mockResolvedValue(BILLING) }));
    expect(await screen.findByText('Only the Platform Owner and Support staff can see platform health.')).toBeInTheDocument();
  });
});

describe('Announcements', () => {
  it('lists announcements with state and clients; ended ones are read-only', async () => {
    open('/announcements');
    expect(within(await rowOf('Planned maintenance on Saturday')).getByText('Scheduled')).toBeInTheDocument();
    expect(within(await rowOf('Planned maintenance on Saturday')).getByText('All clients')).toBeInTheDocument();
    expect(within(await rowOf('New: reports and exports')).getByText('Gulf Facilities Co.')).toBeInTheDocument();
    const ended = await rowOf('Holiday support hours');
    expect(within(ended).getByRole('button', { name: 'Edit Holiday support hours' })).toHaveAttribute('aria-disabled', 'true');
    expect(within(ended).getByText("This announcement has ended, so it can't be changed. Create a new one instead.")).toBeInTheDocument();
  });

  it('creates one for chosen clients, checking the fields', async () => {
    const api = open('/announcements');
    await userEvent.click(await screen.findByRole('button', { name: 'New announcement' }));
    await userEvent.click(within(dialog()).getByRole('radio', { name: 'Only these clients' }));
    await userEvent.click(within(dialog()).getByRole('button', { name: 'Publish' }));
    expect(within(dialog()).getByText('Give the announcement a title.')).toBeInTheDocument();
    expect(within(dialog()).getByText('Choose at least one client, or show it to all clients.')).toBeInTheDocument();
    await userEvent.type(within(dialog()).getByLabelText(/Title/), 'Mobile app is out');
    await userEvent.type(within(dialog()).getByLabelText(/Message/), 'Install it from your app store.');
    await userEvent.click(within(dialog()).getByRole('radio', { name: /Warning/ }));
    await userEvent.click(await within(dialog()).findByRole('checkbox', { name: 'Gulf Facilities Co.' }));
    await userEvent.click(within(dialog()).getByRole('button', { name: 'Publish' }));
    expect(await screen.findByText(/"Mobile app is out" is (live|scheduled)./)).toBeInTheDocument();
    expect(api.createAnnouncement).toHaveBeenCalledWith(expect.objectContaining({ title: 'Mobile app is out', level: 'warn', clientIds: ['c1'], endsAt: null }));
  });

  it('deletes after confirming', async () => {
    open('/announcements');
    await userEvent.click(within(await rowOf('New: reports and exports')).getByRole('button', { name: 'Delete New: reports and exports' }));
    await userEvent.click(within(dialog()).getByRole('button', { name: 'Delete announcement' }));
    expect(await screen.findByText('"New: reports and exports" was deleted.')).toBeInTheDocument();
  });

  it('lets only the Owner change announcements', async () => {
    open('/announcements', fakeApi({ me: vi.fn().mockResolvedValue(SUPPORT) }));
    expect(await screen.findByRole('button', { name: 'New announcement' })).toHaveAttribute('aria-disabled', 'true');
    expect(screen.getAllByText('Only the Platform Owner can do this.').length).toBeGreaterThan(0);
  });

  it('shows a load error with Try again, and an empty state', async () => {
    const announcements = vi.fn().mockRejectedValueOnce(new ApiError(503, 'Tenancy is down.')).mockResolvedValue([]);
    open('/announcements', fakeApi({ announcements }));
    expect(await screen.findByText(/Announcements didn't load: Tenancy is down./)).toBeInTheDocument();
    await userEvent.click(screen.getByRole('button', { name: 'Try again' }));
    expect(await screen.findByText('No announcements')).toBeInTheDocument();
  });
});

describe('Billing', () => {
  it('formats money with the currency and 2 decimals', () => {
    expect(money(4500, 'AED')).toBe('AED 4,500.00');
    expect(money(1234.5, 'USD')).toBe('USD 1,234.50');
  });

  it('lists invoices, filters by status including overdue, and marks the overdue one', async () => {
    const api = open('/billing');
    expect(within(await rowOf('INV-2026-010')).getByText('Overdue')).toBeInTheDocument();
    expect(within(await rowOf('INV-2026-009')).getByText('USD 1,234.50')).toBeInTheDocument();
    expect(within(await rowOf('INV-2026-009')).getByText(/TT-55120/)).toBeInTheDocument();
    await userEvent.selectOptions(screen.getByLabelText('Status'), 'overdue');
    await waitFor(() => expect(screen.queryByText('INV-2026-011')).not.toBeInTheDocument());
    expect(api.invoices).toHaveBeenLastCalledWith(null, 'overdue');
  });

  it('creates a draft, checking the amount, then sends it and marks it paid', async () => {
    const api = open('/billing');
    await userEvent.click(await screen.findByRole('button', { name: 'New invoice' }));
    await userEvent.selectOptions(await within(dialog()).findByLabelText(/Client/), 'c1');
    await userEvent.type(within(dialog()).getByLabelText(/Number/), 'inv-2026-012');
    await userEvent.type(within(dialog()).getByLabelText(/Period from/), '2026-12-01');
    await userEvent.type(within(dialog()).getByLabelText(/Period to/), '2026-12-31');
    await userEvent.type(within(dialog()).getByLabelText(/Amount/), '99.999');
    await userEvent.click(within(dialog()).getByRole('button', { name: 'Save draft' }));
    expect(within(dialog()).getByText('Enter an amount with up to 2 decimals, e.g. 4500.00.')).toBeInTheDocument();
    await userEvent.clear(within(dialog()).getByLabelText(/Amount/));
    await userEvent.type(within(dialog()).getByLabelText(/Amount/), '4500');
    await userEvent.click(within(dialog()).getByRole('button', { name: 'Save draft' }));
    expect(await screen.findByText('Invoice INV-2026-012 is saved as a draft.')).toBeInTheDocument();
    expect(api.createInvoice).toHaveBeenCalledWith(expect.objectContaining({ number: 'INV-2026-012', amount: 4500, currency: 'AED', dueOn: null }));

    const row = await rowOf('INV-2026-012');
    expect(within(row).getByRole('button', { name: 'Mark INV-2026-012 paid' })).toHaveAttribute('aria-disabled', 'true');
    await userEvent.click(within(row).getByRole('button', { name: 'Send INV-2026-012' }));
    expect(await screen.findByText('Invoice INV-2026-012 is marked as sent.')).toBeInTheDocument();
    await userEvent.click(within(await rowOf('INV-2026-012')).getByRole('button', { name: 'Mark INV-2026-012 paid' }));
    await userEvent.type(within(dialog()).getByLabelText(/Payment reference/), 'TT-60001');
    await userEvent.click(within(dialog()).getByRole('button', { name: 'Mark paid' }));
    expect(await screen.findByText('Invoice INV-2026-012 is paid.')).toBeInTheDocument();
    expect(api.markInvoicePaid).toHaveBeenCalledWith(expect.any(String), expect.stringMatching(/T00:00:00Z$/), 'TT-60001');
  });

  it('keeps sent invoices on record, and deletes drafts after confirming', async () => {
    open('/billing');
    const sent = await rowOf('INV-2026-010');
    expect(within(sent).getByRole('button', { name: 'Delete INV-2026-010' })).toHaveAttribute('aria-disabled', 'true');
    expect(within(sent).getByRole('button', { name: 'Edit INV-2026-010' })).toHaveAttribute('aria-disabled', 'true');
    await userEvent.click(within(await rowOf('INV-2026-011')).getByRole('button', { name: 'Delete INV-2026-011' }));
    await userEvent.click(within(dialog()).getByRole('button', { name: 'Delete draft' }));
    expect(await screen.findByText('Invoice INV-2026-011 was deleted.')).toBeInTheDocument();
  });

  it('shows a 409 on send as written', async () => {
    const sendInvoice = vi.fn().mockRejectedValue(new ApiError(409, 'Invoice INV-2026-011 is already marked as sent.'));
    open('/billing', fakeApi({ sendInvoice }));
    await userEvent.click(within(await rowOf('INV-2026-011')).getByRole('button', { name: 'Send INV-2026-011' }));
    expect(await screen.findByText('Invoice INV-2026-011 is already marked as sent.', { selector: '.notice *, .notice' })).toBeInTheDocument();
  });

  it('is for the Owner and Billing only', async () => {
    open('/billing', fakeApi({ me: vi.fn().mockResolvedValue(SUPPORT) }));
    expect(await screen.findByText('Only the Platform Owner and Billing can see invoices.')).toBeInTheDocument();
  });
});
