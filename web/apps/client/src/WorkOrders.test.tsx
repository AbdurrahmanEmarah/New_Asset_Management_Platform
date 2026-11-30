import { screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { describe, expect, it, vi } from 'vitest';
import { ApiError } from '../../../shared/api/http';
import { renderWorkspace } from './test-utils';

const row = async (text: string) => (await screen.findByText(text)).closest('tr')!;

describe('Work orders list and board', () => {
  it('lists work orders with status, priority, assignee and overdue dates', async () => {
    renderWorkspace('/work-orders');
    const leak = await row('Water leak above the server room ceiling');
    expect(within(leak).getByText('WO-000001')).toHaveAttribute('href', '/work-orders/wo1');
    expect(within(leak).getByText('Requested')).toBeInTheDocument();
    expect(within(leak).getByText('Urgent')).toBeInTheDocument();
    expect(within(leak).getByText('Unassigned')).toBeInTheDocument();
    expect(within(await row('Quarterly chiller service')).getByText(/Overdue · 25 Nov 2026/)).toBeInTheDocument();
    expect(screen.getByText('1–6 of 6 work orders')).toBeInTheDocument();
  });

  it('filters by status, overdue, mine and search', async () => {
    const { workorders } = renderWorkspace('/work-orders');
    await row('Condenser fan 2 vibration high');
    await userEvent.selectOptions(screen.getByLabelText('Status'), 'on_hold');
    expect(await screen.findByText('10,000 km service')).toBeInTheDocument();
    await waitFor(() => expect(screen.queryByText('Condenser fan 2 vibration high')).not.toBeInTheDocument());
    await userEvent.selectOptions(screen.getByLabelText('Status'), '');
    await userEvent.click(screen.getByLabelText('Overdue'));
    await waitFor(() => expect(workorders.list).toHaveBeenLastCalledWith(expect.objectContaining({ overdue: true })));
    await userEvent.click(screen.getByLabelText('Mine'));
    await userEvent.type(screen.getByLabelText('Search by number or title'), 'zzz');
    expect(await screen.findByText('No work orders match')).toBeInTheDocument();
  });

  it('shows a board with a column per status', async () => {
    renderWorkspace('/work-orders?view=board');
    const progress = await screen.findByRole('region', { name: 'In progress' });
    expect(await within(progress).findByText('Quarterly chiller service')).toBeInTheDocument();
    expect(within(screen.getByRole('region', { name: 'On hold' })).getByText('10,000 km service')).toBeInTheDocument();
    expect(screen.getByRole('radio', { name: 'Board' })).toHaveAttribute('aria-checked', 'true');
  });

  it("shows the service's 409 while assets are still loading, with Try again", async () => {
    const list = vi.fn()
      .mockRejectedValueOnce(new ApiError(409, "Your company's assets are still being loaded into work orders. Try again in a few seconds."))
      .mockResolvedValue({ items: [], total: 0, page: 1, pageSize: 25 });
    renderWorkspace('/work-orders', { assets: { workorders: { list } } });
    expect(await screen.findByText(/assets are still being loaded into work orders/)).toBeInTheDocument();
    await userEvent.click(screen.getByRole('button', { name: 'Try again' }));
    expect(await screen.findByText('No work orders yet')).toBeInTheDocument();
  });

  it('raises a new work order for a chosen asset', async () => {
    const { workorders } = renderWorkspace('/work-orders');
    await userEvent.click(await screen.findByRole('button', { name: /New work order/ }));
    const dialog = screen.getByRole('dialog', { name: 'New work order' });
    await userEvent.click(within(dialog).getByRole('button', { name: 'Raise work order' }));
    expect(within(dialog).getByText('Choose the asset this is about.')).toBeInTheDocument();
    await userEvent.type(within(dialog).getByLabelText(/^Asset/), 'CH-3');
    await userEvent.click(await within(dialog).findByRole('button', { name: /Chiller CH-3/ }));
    await userEvent.type(within(dialog).getByLabelText(/What is wrong/), 'Noisy compressor');
    await userEvent.selectOptions(within(dialog).getByLabelText('Priority'), 'high');
    await userEvent.click(within(dialog).getByRole('button', { name: '+ Add step' }));
    await userEvent.type(within(dialog).getByLabelText('Step 1'), 'Measure noise');
    await userEvent.type(within(dialog).getByLabelText('Reading unit for step 1'), 'dB');
    await userEvent.click(within(dialog).getByRole('button', { name: 'Raise work order' }));
    expect(workorders.raise).toHaveBeenCalledWith({ assetId: 'a2', title: 'Noisy compressor', description: '', priority: 'high', dueOn: null, checklist: [{ text: 'Measure noise', unit: 'dB' }] });
    expect(await screen.findByText('WO-000007 was raised.')).toBeInTheDocument();
  });

  it('says why New work order is disabled without workorders.request', async () => {
    renderWorkspace('/work-orders', { withoutPermissions: ['workorders.request'] });
    expect(await screen.findByRole('button', { name: /New work order/ })).toHaveAccessibleDescription('You need the workorders.request permission to raise work requests. Ask an Admin.');
  });
});

describe('Work order detail', () => {
  it('shows allowed actions and disables the rest with their reasons', async () => {
    renderWorkspace('/work-orders/wo2');
    expect(await screen.findByRole('heading', { name: 'Condenser fan 2 vibration high', level: 1 })).toBeInTheDocument();
    const bar = screen.getByRole('group', { name: 'Move this work order' });
    expect(within(bar).getByRole('button', { name: 'Start' })).not.toHaveAttribute('aria-disabled');
    expect(within(bar).getByRole('button', { name: 'Approve' })).toHaveAccessibleDescription('Only requested work can be approved.');
    expect(within(bar).getByRole('button', { name: 'Close' })).toHaveAccessibleDescription('Only completed work can be closed.');
  });

  it('shows a permission reason from actions[]', async () => {
    renderWorkspace('/work-orders/wo1', { assets: { work: { whoReason: (a) => (a === 'approve' ? 'You need "Approve and cancel work" at Tower B.' : null) } } });
    const approve = await screen.findByRole('button', { name: 'Approve' });
    expect(approve).toHaveAccessibleDescription('You need "Approve and cancel work" at Tower B.');
  });

  it('approves, assigns from the picker, and starts', async () => {
    const { workorders } = renderWorkspace('/work-orders/wo6');
    await userEvent.click(await screen.findByRole('button', { name: 'Assign' }));
    const dialog = screen.getByRole('dialog', { name: 'Assign WO-000006' });
    expect(workorders.assignees).toHaveBeenCalledWith('a2');
    await userEvent.selectOptions(within(dialog).getByLabelText(/Technician/), await within(dialog).findByRole('option', { name: 'Sara Nasser' }));
    await userEvent.click(within(dialog).getByRole('button', { name: 'Assign' }));
    expect(await screen.findByText('WO-000006 is assigned to Sara Nasser.')).toBeInTheDocument();
    await userEvent.click(screen.getByRole('button', { name: 'Start' }));
    expect(await screen.findByText('In progress', { selector: '.pill' })).toBeInTheDocument();
    expect(screen.getByText('WO-000006: work started.')).toBeInTheDocument();
  });

  it('asks for a reason to put work on hold', async () => {
    const { workorders } = renderWorkspace('/work-orders/wo2');
    await userEvent.click(await screen.findByRole('button', { name: 'Put on hold' }));
    const dialog = screen.getByRole('dialog', { name: 'Put on hold WO-000002?' });
    await userEvent.click(within(dialog).getByRole('button', { name: 'Put on hold' }));
    expect(within(dialog).getByText(/Say why, in a few words/)).toBeInTheDocument();
    await userEvent.type(within(dialog).getByLabelText(/Reason/), 'Waiting for a fan motor');
    await userEvent.click(within(dialog).getByRole('button', { name: 'Put on hold' }));
    expect(workorders.withReason).toHaveBeenCalledWith('wo2', 'hold', 'Waiting for a fan motor');
    expect(await screen.findByText('On hold: Waiting for a fan motor')).toBeInTheDocument();
  });

  it('needs a reading for steps with a unit, using the field error', async () => {
    const { workorders } = renderWorkspace('/work-orders/wo3');
    const step = await screen.findByRole('checkbox', { name: /Record compressor current/ });
    await userEvent.click(step);
    expect(await screen.findByText('"Record compressor current" needs a reading in A before it can be ticked.')).toBeInTheDocument();
    await userEvent.type(screen.getByLabelText('Reading for Record compressor current (A)'), '42.5');
    await userEvent.click(step);
    expect(workorders.tick).toHaveBeenLastCalledWith('wo3', 'c3', true, 42.5);
    await waitFor(() => expect(screen.getByRole('checkbox', { name: /Record compressor current/ })).toBeChecked());
    expect(screen.getByRole('button', { name: 'Mark complete' })).toHaveAccessibleDescription('Tick the 1 remaining checklist step first.');
  });

  it('adds notes and labour to the timeline', async () => {
    renderWorkspace('/work-orders/wo3');
    await userEvent.type(await screen.findByLabelText('Add a note'), 'Ordered new coil cleaner');
    await userEvent.click(screen.getByRole('button', { name: 'Add note' }));
    const timeline = await screen.findByRole('region', { name: 'Timeline' });
    expect(await within(timeline).findByText('Ordered new coil cleaner')).toBeInTheDocument();
    await userEvent.type(screen.getByLabelText('Minutes worked'), 'abc');
    await userEvent.click(screen.getByRole('button', { name: 'Log labour' }));
    expect(screen.getByText(/Enter the time spent in whole minutes/)).toBeInTheDocument();
    await userEvent.clear(screen.getByLabelText('Minutes worked'));
    await userEvent.type(screen.getByLabelText('Minutes worked'), '90');
    await userEvent.click(screen.getByRole('button', { name: 'Log labour' }));
    expect(await screen.findByText('1 h 30 min of labour was logged.')).toBeInTheDocument();
    expect(screen.getByText('2 h 15 min')).toBeInTheDocument();
  });

  it('disables Edit with cannotEditReason on finished work, and reopens with a reason', async () => {
    renderWorkspace('/work-orders/wo5');
    expect(await screen.findByRole('button', { name: 'Edit' })).toHaveAccessibleDescription("WO-000005 is completed, so it can't be edited. Reopen it first.");
    await userEvent.click(screen.getByRole('button', { name: 'Reopen' }));
    await userEvent.type(within(screen.getByRole('dialog')).getByLabelText(/Reason/), 'Thermostat failed again');
    await userEvent.click(within(screen.getByRole('dialog')).getByRole('button', { name: 'Reopen' }));
    expect(await screen.findByText('WO-000005 is assigned.')).toBeInTheDocument();
  });

  it('shows a load error with a retry', async () => {
    const get = vi.fn().mockRejectedValueOnce(new ApiError(404, 'No work order has this id.'));
    renderWorkspace('/work-orders/zz', { assets: { workorders: { get } } });
    expect(await screen.findByText(/This work order didn't load: No work order has this id./)).toBeInTheDocument();
  });
});

describe('Work orders on an asset', () => {
  it('reports a fault with the asset prefilled', async () => {
    const { workorders } = renderWorkspace('/assets/a1');
    await userEvent.click(await screen.findByRole('button', { name: 'Report a fault' }));
    const dialog = screen.getByRole('dialog', { name: 'Report a fault on HVAC-000417' });
    await userEvent.type(within(dialog).getByLabelText(/What is wrong/), 'Water dripping from unit');
    await userEvent.click(within(dialog).getByRole('button', { name: 'Report fault' }));
    expect(workorders.raise).toHaveBeenCalledWith(expect.objectContaining({ assetId: 'a1', title: 'Water dripping from unit' }));
    expect(await screen.findByText('WO-000007 was raised for HVAC-000417.')).toBeInTheDocument();
  });

  it("lists the asset's work orders in its tab", async () => {
    const { workorders } = renderWorkspace('/assets/a1?tab=workorders');
    expect(await screen.findByText('Quarterly chiller service')).toBeInTheDocument();
    expect(screen.getByText('Condenser fan 2 vibration high')).toBeInTheDocument();
    expect(workorders.list).toHaveBeenCalledWith(expect.objectContaining({ assetId: 'a1' }));
  });
});

describe('Maintenance schedules', () => {
  it('lists schedules with interval, next due and status', async () => {
    renderWorkspace('/settings/maintenance');
    const chiller = await row('Quarterly chiller service');
    expect(within(chiller).getByText('Every 3 months')).toBeInTheDocument();
    expect(within(chiller).getByText('25 Feb 2027')).toBeInTheDocument();
    expect(within(chiller).getByText('1 open work order')).toBeInTheDocument();
    const fleet = await row('Fleet service');
    expect(within(fleet).getByText('Every 10,000 km')).toBeInTheDocument();
    expect(within(fleet).getByText('Paused')).toBeInTheDocument();
  });

  it('creates a schedule for an asset type at a site', async () => {
    const { workorders } = renderWorkspace('/settings/maintenance');
    await userEvent.click(await screen.findByRole('button', { name: /New schedule/ }));
    const dialog = screen.getByRole('dialog', { name: 'New maintenance schedule' });
    await userEvent.click(within(dialog).getByRole('button', { name: 'Add schedule' }));
    expect(within(dialog).getByText(/Give the schedule a title/)).toBeInTheDocument();
    expect(within(dialog).getByText('Choose the asset.')).toBeInTheDocument();
    await userEvent.type(within(dialog).getByRole('textbox', { name: 'Title' }), 'Monthly filter change');
    await userEvent.click(within(dialog).getByRole('radio', { name: /Every asset of a type/ }));
    await userEvent.selectOptions(await within(dialog).findByLabelText(/Asset type/), 't-hvac');
    await userEvent.selectOptions(within(dialog).getByLabelText(/^Site/), 'hq');
    await userEvent.clear(within(dialog).getByLabelText(/^Every/));
    await userEvent.type(within(dialog).getByLabelText(/^Every/), '1');
    await userEvent.click(within(dialog).getByRole('button', { name: 'Add schedule' }));
    expect(workorders.createSchedule).toHaveBeenCalledWith(expect.objectContaining({ title: 'Monthly filter change', assetId: null, assetTypeId: 't-hvac', siteId: 'hq', every: 1, unit: 'months' }));
    expect(await screen.findByText('"Monthly filter change" was added.')).toBeInTheDocument();
  });

  it('pauses a schedule, and explains why one with open work orders cannot be deleted', async () => {
    renderWorkspace('/settings/maintenance');
    await userEvent.click(await screen.findByRole('button', { name: 'Pause Quarterly chiller service' }));
    expect(await screen.findByText(/"Quarterly chiller service" is paused/)).toBeInTheDocument();
    await userEvent.click(screen.getByRole('button', { name: 'Delete Quarterly chiller service' }));
    await userEvent.click(within(screen.getByRole('dialog')).getByRole('button', { name: 'Delete schedule' }));
    expect(await screen.findByText(/has 1 open work order. Close or cancel it first, or pause the schedule instead./)).toBeInTheDocument();
  });

  it('says why changes are blocked without pm.manage', async () => {
    renderWorkspace('/settings/maintenance', { withoutPermissions: ['pm.manage'] });
    expect(await screen.findByRole('button', { name: /New schedule/ })).toHaveAccessibleDescription('You need the pm.manage permission to change maintenance schedules. Ask an Admin.');
  });

  it('shows load errors with a retry, and an empty state', async () => {
    const schedules = vi.fn().mockRejectedValueOnce(new ApiError(500, 'The server had a problem.')).mockResolvedValue([]);
    renderWorkspace('/settings/maintenance', { assets: { workorders: { schedules } } });
    expect(await screen.findByText(/Schedules didn't load/)).toBeInTheDocument();
    await userEvent.click(screen.getByRole('button', { name: 'Try again' }));
    expect(await screen.findByText('No maintenance schedules yet')).toBeInTheDocument();
  });
});

describe('Dashboard', () => {
  it('shows open, overdue, due-this-week and mine counts, each linking to the list', async () => {
    vi.useFakeTimers({ shouldAdvanceTime: true, now: new Date('2026-11-29T12:00:00Z') });
    renderWorkspace('/dashboard');
    const open = await screen.findByRole('link', { name: 'Open work orders: 5' });
    expect(open).toHaveAttribute('href', '/work-orders?view=board');
    expect(screen.getByRole('link', { name: 'Overdue: 1' })).toHaveAttribute('href', '/work-orders?overdue=1');
    expect(screen.getByRole('link', { name: 'Due this week: 3' })).toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'Assigned to me: 0' })).toHaveAttribute('href', '/work-orders?mine=1');
    vi.useRealTimers();
  });
});

describe('Service history on an asset', () => {
  it('shows when it was last serviced and links each completed work order', async () => {
    renderWorkspace('/assets/a2');
    expect(await screen.findByText('21 Nov 2026')).toBeInTheDocument();
    await userEvent.click(screen.getByRole('tab', { name: 'Service history' }));
    const link = await screen.findByRole('link', { name: 'WO-000005' });
    expect(link).toHaveAttribute('href', '/work-orders/wo5');
    expect(screen.getByText(/Thermostat replaced and tested/)).toBeInTheDocument();
  });

  it('says when an asset has not been serviced yet', async () => {
    renderWorkspace('/assets/a3?tab=service');
    expect(await screen.findByText('No service history yet')).toBeInTheDocument();
    await userEvent.click(screen.getByRole('tab', { name: 'Overview' }));
    expect(await screen.findByText('Not yet')).toBeInTheDocument();
  });
});
