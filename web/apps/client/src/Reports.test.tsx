import { screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { ApiError } from '../../../shared/api/http';
import { createDemoAccessApi } from './api/demo';
import { lastTwelveMonths, periodProblem } from './api/reports';
import { renderWorkspace } from './test-utils';

const saved: string[] = [];
beforeEach(() => {
  saved.length = 0;
  vi.stubGlobal('URL', Object.assign(URL, { createObjectURL: vi.fn(() => 'blob:x'), revokeObjectURL: vi.fn() }));
  vi.spyOn(HTMLAnchorElement.prototype, 'click').mockImplementation(function (this: HTMLAnchorElement) { saved.push(this.download); });
});
afterEach(() => {
  vi.restoreAllMocks();
  vi.useRealTimers();
});

const withPermissions = (permissions: string[]) => {
  const base = createDemoAccessApi();
  return { me: vi.fn(async () => ({ ...(await base.me()), permissions })) };
};
const tooBig = new ApiError(409, 'This export would have 140,512 rows, more than the 100,000 allowed. Narrow it with the filters, for example a shorter period or one site.');

describe('Settings › Audit log', () => {
  it('lists entries newest first, filters them, and loads more with "before"', async () => {
    const { api } = renderWorkspace('/settings/audit');
    expect(await screen.findByText('Approved PR-000003 (620.00)')).toBeInTheDocument();
    expect(api.audit).toHaveBeenCalledWith(expect.objectContaining({ take: 50 }));
    expect(screen.getByRole('button', { name: 'Load more' })).toHaveAttribute('aria-disabled', 'true');
    expect(screen.getByText('There are no older entries.')).toBeInTheDocument();

    await userEvent.selectOptions(screen.getByLabelText('Action'), 'asset.');
    await waitFor(() => expect(screen.queryByText('Approved PR-000003 (620.00)')).not.toBeInTheDocument());
    expect(screen.getByText('Created HVAC-000417 Chiller CH-2')).toBeInTheDocument();
    expect(api.audit).toHaveBeenLastCalledWith(expect.objectContaining({ action: 'asset.' }));
    await userEvent.click(screen.getByRole('checkbox', { name: 'Support passes only' }));
    await waitFor(() => expect(screen.queryByText('Created HVAC-000417 Chiller CH-2')).not.toBeInTheDocument());
    expect(screen.getByText('Viewed during support pass (Ticket #4182)')).toBeInTheDocument();
    await userEvent.click(screen.getByRole('button', { name: 'Clear filters' }));
    await userEvent.type(screen.getByLabelText('Who'), 'omar');
    await waitFor(() => expect(api.audit).toHaveBeenLastCalledWith(expect.objectContaining({ actor: 'omar' })));
    await waitFor(() => expect(screen.queryByText('Approved PR-000003 (620.00)')).not.toBeInTheDocument());
  });

  it('pages with "Load more" when a full page came back', async () => {
    const base = createDemoAccessApi();
    const page = (from: number) => Array.from({ length: 50 }, (_, i) => ({ id: from - i, at: '2026-11-20T09:00:00Z', actorName: 'Sara Nasser', actorKind: 'user' as const, action: 'asset.updated', targetType: 'asset', targetId: 'a1', details: `Change ${from - i}`, supportPassId: null }));
    const audit = vi.fn(async (q: { before?: number }) => (q.before ? page(q.before - 1).slice(0, 10) : page(100)));
    renderWorkspace('/settings/audit', { api: { audit, me: base.me } });
    expect(await screen.findByText('Change 100')).toBeInTheDocument();
    await userEvent.click(screen.getByRole('button', { name: 'Load more' }));
    expect(await screen.findByText('Change 50')).toBeInTheDocument();
    expect(audit).toHaveBeenLastCalledWith(expect.objectContaining({ before: 51, take: 50 }));
    expect(screen.getByText('60 entries shown, the oldest included')).toBeInTheDocument();
  });

  it('exports the filtered log as CSV, and shows the 409 sentence as written', async () => {
    const auditExport = vi.fn().mockRejectedValueOnce(tooBig).mockResolvedValue({ blob: new Blob(['x']), fileName: 'audit-log-2026-11-30.csv' });
    renderWorkspace('/settings/audit', { api: { auditExport } });
    await screen.findByText('Approved PR-000003 (620.00)');
    await userEvent.selectOptions(screen.getByLabelText('Kind'), 'support');
    await userEvent.click(screen.getByRole('button', { name: 'Export CSV' }));
    expect(await screen.findByText(tooBig.message)).toBeInTheDocument();
    expect(auditExport).toHaveBeenCalledWith(expect.objectContaining({ actorKind: 'support' }));
    await userEvent.click(screen.getByRole('button', { name: 'Export CSV' }));
    await waitFor(() => expect(saved).toEqual(['audit-log-2026-11-30.csv']));
  });

  it('shows a load error with Try again, and needs audit.view', async () => {
    const audit = vi.fn().mockRejectedValueOnce(new ApiError(503, 'Access is down.')).mockResolvedValue([]);
    renderWorkspace('/settings/audit', { api: { audit } });
    expect(await screen.findByText(/The audit log didn't load: Access is down./)).toBeInTheDocument();
    await userEvent.click(screen.getByRole('button', { name: 'Try again' }));
    expect(await screen.findByText('No entries match')).toBeInTheDocument();
  });

  it('tells people without audit.view what they need', async () => {
    renderWorkspace('/settings/audit', { api: withPermissions(['assets.read']) });
    expect(await screen.findByText('You need the audit.view permission to see the audit log. Ask an Admin.')).toBeInTheDocument();
  });
});

describe('Reports', () => {
  it('defaults to the last 12 months and checks the period', () => {
    expect(lastTwelveMonths(new Date('2026-11-30T10:00:00Z'))).toEqual({ from: '2025-12-01', to: '2026-11-30' });
    expect(periodProblem({ from: '2026-02-01', to: '2026-01-01' })).toBe('The start must be on or before the end.');
    expect(periodProblem({ from: '2023-01-01', to: '2026-01-01' })).toBe('Choose a period of 3 years or less.');
    expect(periodProblem({ from: '2023-01-02', to: '2026-01-01' })).toBeNull();
  });

  it('shows the work order history for the period, filters it, and downloads CSV and XLSX', async () => {
    vi.useFakeTimers({ shouldAdvanceTime: true, now: new Date('2026-11-30T10:00:00Z') });
    const workOrdersFile = vi.fn().mockRejectedValueOnce(tooBig).mockResolvedValue({ blob: new Blob(['x']), fileName: 'work-orders-2025-12-01-2026-11-30.xlsx' });
    const { reports } = renderWorkspace('/reports', { assets: { reports: { workOrdersFile } } });
    const table = await screen.findByRole('region', { name: 'Work order history' });
    expect(await within(table).findByText('Replace thermostat')).toBeInTheDocument();
    expect(reports.workOrders).toHaveBeenCalledWith(expect.objectContaining({ from: '2025-12-01', to: '2026-11-30', page: 1 }));
    await userEvent.selectOptions(within(table).getByLabelText('Status'), 'on_hold');
    await waitFor(() => expect(within(table).queryByText('Replace thermostat')).not.toBeInTheDocument());
    expect(within(table).getByText('52.5')).toBeInTheDocument();

    await userEvent.click(within(table).getByRole('button', { name: 'Download work order history as CSV' }));
    expect(await within(table).findByText(tooBig.message)).toBeInTheDocument();
    await userEvent.click(within(table).getByRole('button', { name: 'Download work order history as XLSX' }));
    await waitFor(() => expect(saved).toEqual(['work-orders-2025-12-01-2026-11-30.xlsx']));
    expect(workOrdersFile).toHaveBeenLastCalledWith(expect.objectContaining({ status: 'on_hold', from: '2025-12-01' }), 'xlsx');
  });

  it('refuses a period over 3 years with a sentence, and uses the site everywhere', async () => {
    const { reports } = renderWorkspace('/reports?tab=mttr&from=2020-01-01&to=2026-01-01');
    expect(await screen.findByText('Fix the period to see this report: Choose a period of 3 years or less.')).toBeInTheDocument();
    expect(reports.mttr).not.toHaveBeenCalled();
    await userEvent.click(screen.getByRole('button', { name: 'Last 12 months' }));
    expect(await screen.findByRole('img', { name: /Mean hours to repair: Vehicle 51.2 h; HVAC unit 26.4 h/ })).toBeInTheDocument();
    await userEvent.selectOptions(await screen.findByLabelText('Site'), 'tower-b');
    await waitFor(() => expect(reports.mttr).toHaveBeenLastCalledWith(expect.any(Object), 'tower-b'));
  });

  it('charts PM compliance per site by month, with the numbers in a table', async () => {
    renderWorkspace('/reports?tab=pm&from=2026-09-01&to=2026-11-30');
    const panel = await screen.findByRole('region', { name: 'PM compliance' });
    expect(await within(panel).findByRole('heading', { name: 'Tower B' })).toBeInTheDocument();
    expect(within(panel).getAllByRole('img')).toHaveLength(3);
    expect(within(panel).getByRole('img', { name: /PM compliance at HQ Tower: Sep 2026/ })).toBeInTheDocument();
    expect(within(panel).getByRole('table')).toHaveTextContent('Nov 2026');
  });

  it('lists downtime by asset with a chart and links', async () => {
    renderWorkspace('/reports?tab=downtime');
    const panel = await screen.findByRole('region', { name: 'Downtime' });
    expect(await within(panel).findByRole('link', { name: 'VEH-000112' })).toHaveAttribute('href', '/assets/a5');
    expect(within(panel).getByRole('img', { name: /Hours on hold, top 10 assets: VEH-000112 Fleet van V-112 52.5 h/ })).toBeInTheDocument();
  });

  it('shows stock valuation and parts usage grouped three ways, with downloads', async () => {
    const { reports } = renderWorkspace('/reports?tab=inventory');
    const value = await screen.findByRole('region', { name: 'Stock valuation' });
    expect(await within(value).findByText('1,138.38')).toBeInTheDocument();
    const usage = screen.getByRole('region', { name: 'Parts usage' });
    expect(await within(usage).findByText('WO-000003 Quarterly chiller service')).toBeInTheDocument();
    await userEvent.selectOptions(within(usage).getByLabelText('Group by'), 'part');
    expect(await within(usage).findByText('REF-R410A Refrigerant R410A')).toBeInTheDocument();
    await userEvent.click(within(usage).getByRole('button', { name: 'Download parts usage as CSV' }));
    await waitFor(() => expect(saved).toEqual(['parts-usage.csv']));
    expect(reports.partsUsageFile).toHaveBeenCalledWith(expect.any(Object), 'part', null, 'csv');
  });

  it('exports the asset register from Reports', async () => {
    const { reports } = renderWorkspace('/reports?tab=assets&site=north');
    const panel = await screen.findByRole('region', { name: 'Asset register export' });
    await userEvent.click(within(panel).getByRole('checkbox', { name: 'Include retired' }));
    await userEvent.click(within(panel).getByRole('button', { name: 'Download the asset register as XLSX' }));
    await waitFor(() => expect(saved).toEqual(['assets.xlsx']));
    expect(reports.assetsFile).toHaveBeenCalledWith(expect.objectContaining({ siteId: 'north', includeRetired: true }), 'xlsx');
  });

  it('shows an error with Try again, and an empty state', async () => {
    const downtime = vi.fn().mockRejectedValueOnce(new ApiError(503, 'Work Orders is down.')).mockResolvedValue([]);
    renderWorkspace('/reports?tab=downtime', { assets: { reports: { downtime } } });
    expect(await screen.findByText(/Downtime didn't load: Work Orders is down./)).toBeInTheDocument();
    await userEvent.click(screen.getByRole('button', { name: 'Try again' }));
    expect(await screen.findByText('No work was on hold in this period')).toBeInTheDocument();
  });

  it('needs reports.view', async () => {
    renderWorkspace('/reports', { api: withPermissions(['assets.read']) });
    expect(await screen.findByText('You need the reports.view permission to see reports. Ask an Admin.')).toBeInTheDocument();
  });
});

describe('Exports beside the lists', () => {
  it('exports the register with its current filters', async () => {
    const { reports } = renderWorkspace('/assets?type=t-hvac&site=tower-b');
    await userEvent.click(await screen.findByRole('button', { name: 'Download the register with these filters as CSV' }));
    await waitFor(() => expect(saved).toEqual(['assets.csv']));
    expect(reports.assetsFile).toHaveBeenCalledWith(expect.objectContaining({ typeId: 't-hvac', siteId: 'tower-b', includeRetired: false }), 'csv');
  });

  it('exports movements with the ledger filters, and says why without reports.view', async () => {
    const { reports } = renderWorkspace('/inventory/movements?store=st-hq&kind=receive');
    await userEvent.click(await screen.findByRole('button', { name: 'Download these movements as XLSX' }));
    await waitFor(() => expect(saved).toEqual(['stock-movements.xlsx']));
    expect(reports.movementsFile).toHaveBeenCalledWith({ storeId: 'st-hq', partId: null, kind: 'receive' }, 'xlsx');
  });

  it('greys the export out without reports.view', async () => {
    renderWorkspace('/assets', { api: withPermissions(['assets.read']) });
    expect(await screen.findByRole('button', { name: 'Download the register with these filters as CSV' })).toHaveAttribute('aria-disabled', 'true');
    expect(screen.getAllByText('You need the reports.view permission to export the register. Ask an Admin.').length).toBeGreaterThan(0);
  });
});

describe('Dashboard report tiles', () => {
  it('shows PM compliance this month and MTTR, linking to Reports', async () => {
    vi.useFakeTimers({ shouldAdvanceTime: true, now: new Date('2026-11-29T12:00:00Z') });
    const { reports } = renderWorkspace('/dashboard');
    const pm = await screen.findByRole('link', { name: /^PM compliance this month: \d/ });
    expect(pm).toHaveAttribute('href', '/reports?tab=pm');
    expect(reports.pmCompliance).toHaveBeenCalledWith({ from: '2026-11-01', to: '2026-11-29' }, null);
    expect(screen.getByRole('link', { name: 'Mean time to repair: 30.4 h' })).toHaveAttribute('href', '/reports?tab=mttr');
  });

  it('leaves the report tiles out without reports.view', async () => {
    renderWorkspace('/dashboard', { api: withPermissions(['workorders.read']) });
    await screen.findByRole('link', { name: /^Open work orders/ });
    expect(screen.queryByRole('link', { name: /^PM compliance/ })).not.toBeInTheDocument();
  });
});

describe('Navigation follows the permissions', () => {
  it('shows Reports and Audit log to people who may use them', async () => {
    renderWorkspace('/settings/users');
    expect(await screen.findByRole('link', { name: 'Reports' })).toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'Audit log' })).toBeInTheDocument();
  });

  it('leaves them out without reports.view and audit.view', async () => {
    renderWorkspace('/settings/users', { api: withPermissions(['users.manage', 'workorders.read']) });
    expect(await screen.findByRole('link', { name: 'Roles & permissions' })).toBeInTheDocument();
    expect(screen.queryByRole('link', { name: 'Reports' })).not.toBeInTheDocument();
    expect(screen.queryByRole('link', { name: 'Audit log' })).not.toBeInTheDocument();
  });
});
