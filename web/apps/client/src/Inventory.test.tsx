import { screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { describe, expect, it, vi } from 'vitest';
import { ApiError } from '../../../shared/api/http';
import { createDemoAccessApi } from './api/demo';
import { renderWorkspace } from './test-utils';

const row = async (text: string | RegExp) => (await screen.findByText(text)).closest('tr')!;
const dialog = () => screen.getByRole('dialog');
const withPermissions = (permissions: string[]) => {
  const base = createDemoAccessApi();
  return { me: vi.fn(async () => ({ ...(await base.me()), permissions })) };
};

describe('Inventory › Parts', () => {
  it('lists parts with stock totals, and filters by search, category, asset type and archived', async () => {
    const { inventory } = renderWorkspace('/inventory');
    const filter = await row('FLT-2020');
    expect(within(filter).getByText('30 each')).toBeInTheDocument();
    expect(within(filter).getByText('HVAC unit')).toBeInTheDocument();
    expect(within(await row('REF-R410A')).getByText('6.5')).toBeInTheDocument();
    expect(screen.queryByText('THM-100')).not.toBeInTheDocument();

    await userEvent.type(screen.getByLabelText('Search by number or name'), 'belt');
    await waitFor(() => expect(screen.queryByText('FLT-2020')).not.toBeInTheDocument());
    expect(screen.getByText('BLT-A42')).toBeInTheDocument();
    await userEvent.clear(screen.getByLabelText('Search by number or name'));

    await userEvent.selectOptions(screen.getByLabelText('Fits'), 't-veh');
    expect(await screen.findByText('OIL-15W40')).toBeInTheDocument();
    await waitFor(() => expect(screen.queryByText('FLT-2020')).not.toBeInTheDocument());
    await userEvent.selectOptions(screen.getByLabelText('Fits'), '');
    await userEvent.selectOptions(await screen.findByLabelText('Category'), 'Electrical');
    expect(await screen.findByText('CAP-35')).toBeInTheDocument();
    await userEvent.selectOptions(screen.getByLabelText('Show'), 'archived');
    expect(await screen.findByText('THM-100')).toBeInTheDocument();
    expect(inventory.parts).toHaveBeenLastCalledWith(expect.objectContaining({ category: 'Electrical', active: false }));
  });

  it('shows a load error with Try again, and an empty state', async () => {
    const demo = vi.fn().mockRejectedValueOnce(new ApiError(503, 'Inventory is down.')).mockResolvedValue({ items: [], total: 0, page: 1, pageSize: 25 });
    renderWorkspace('/inventory/parts', { assets: { inventory: { parts: demo } } });
    expect(await screen.findByText(/Parts didn't load: Inventory is down./)).toBeInTheDocument();
    await userEvent.click(screen.getByRole('button', { name: 'Try again' }));
    expect(await screen.findByText('No parts match')).toBeInTheDocument();
  });

  it('adds a part, checking the fields first', async () => {
    renderWorkspace('/inventory/parts');
    await userEvent.click(await screen.findByRole('button', { name: /New part/ }));
    await userEvent.click(within(dialog()).getByRole('button', { name: 'Add part' }));
    expect(within(dialog()).getByText('Give the part a number, e.g. FLT-2020.')).toBeInTheDocument();
    await userEvent.type(within(dialog()).getByLabelText(/Part number/), 'flt-2020');
    await userEvent.type(within(dialog()).getByLabelText(/^Name/), 'Another filter');
    await userEvent.click(within(dialog()).getByRole('button', { name: 'Add part' }));
    expect(await within(dialog()).findByText('FLT-2020 is already used by another part.')).toBeInTheDocument();
    await userEvent.clear(within(dialog()).getByLabelText(/Part number/));
    await userEvent.type(within(dialog()).getByLabelText(/Part number/), 'flt-2424');
    await userEvent.selectOptions(within(dialog()).getByRole('combobox', { name: /^Unit/ }), 'each');
    await userEvent.type(within(dialog()).getByLabelText('Unit cost'), '14.20');
    await userEvent.click(within(dialog()).getByRole('checkbox', { name: 'HVAC unit' }));
    await userEvent.click(within(dialog()).getByRole('button', { name: 'Add part' }));
    expect(await screen.findByRole('heading', { name: 'Another filter' })).toBeInTheDocument();
    expect(screen.getByText('Not stocked anywhere yet')).toBeInTheDocument();
  });

  it('shows stock by store, explains why a part in stock cannot be archived, and restores an archived one', async () => {
    renderWorkspace('/inventory/parts/p1');
    expect(await screen.findByRole('heading', { name: 'Air filter 20×20' })).toBeInTheDocument();
    const byStore = screen.getByRole('region', { name: 'Stock by store' });
    expect((await within(byStore).findByText('HQ main store')).closest('tr')).toHaveTextContent('A-01');
    const archive = screen.getByRole('button', { name: 'Archive' });
    expect(archive).toHaveAttribute('aria-disabled', 'true');
    expect(screen.getByText('FLT-2020 still has 30 each in stock. Issue, transfer or adjust it to 0 first.')).toBeInTheDocument();
    expect(await screen.findByText('Delivery note 4471')).toBeInTheDocument();

    window.history.pushState(null, '', '/inventory/parts/p6');
    renderWorkspace('/inventory/parts/p6');
    await userEvent.click(await screen.findByRole('button', { name: 'Restore' }));
    expect(await screen.findByText('THM-100 is back in use.')).toBeInTheDocument();
  });

  it('says why nothing can be changed without inventory.manage', async () => {
    renderWorkspace('/inventory/parts/p1', { api: withPermissions(['inventory.read']) });
    await screen.findByRole('heading', { name: 'Air filter 20×20' });
    expect(screen.getByRole('button', { name: 'Edit' })).toHaveAttribute('aria-disabled', 'true');
    expect(screen.getAllByText('You need the inventory.manage permission to change parts. Ask an Admin.').length).toBeGreaterThan(0);
  });

  it('tells people without any inventory permission what they need', async () => {
    renderWorkspace('/inventory/parts', { api: withPermissions(['assets.read']) });
    expect(await screen.findByText('You need the inventory.read permission to see parts and stock. Ask an Admin.')).toBeInTheDocument();
  });
});

describe('Inventory › Stores', () => {
  it('lists stores by site, adds one, and shows why a store with stock cannot stop', async () => {
    renderWorkspace('/inventory/stores');
    const hq = await row('HQ main store');
    expect(within(hq).getByRole('link', { name: '1' })).toHaveAttribute('href', '/inventory/stock?store=st-hq&low=1');
    expect(screen.getByRole('columnheader', { name: 'Tower B' })).toBeInTheDocument();

    await userEvent.click(screen.getByRole('button', { name: /New store/ }));
    await userEvent.click(within(dialog()).getByRole('button', { name: 'Add store' }));
    expect(within(dialog()).getByText('Choose the site the store is at.')).toBeInTheDocument();
    await userEvent.selectOptions(within(dialog()).getByLabelText(/Site/), 'wh1');
    await userEvent.type(within(dialog()).getByLabelText(/Name/), 'Bulk store');
    await userEvent.click(within(dialog()).getByRole('button', { name: 'Add store' }));
    expect(await screen.findByText('Bulk store was added.')).toBeInTheDocument();
    expect(await screen.findByRole('columnheader', { name: 'Warehouse 1' })).toBeInTheDocument();

    await userEvent.click(screen.getByRole('button', { name: 'Edit HQ main store' }));
    await userEvent.click(within(dialog()).getByRole('checkbox', { name: /In use/ }));
    await userEvent.click(within(dialog()).getByRole('button', { name: 'Save store' }));
    expect(await within(dialog()).findByText('HQ main store still holds stock. Transfer or adjust it to 0 before you stop using the store.')).toBeInTheDocument();
  });
});

describe('Inventory › Stock', () => {
  it('marks low rows, filters to low only, and saves minimum, reorder quantity and bin', async () => {
    renderWorkspace('/inventory/stock');
    const belts = await row('V-belt A42');
    expect(belts).toHaveClass('row-low');
    expect(within(belts).getByText('Low')).toBeInTheDocument();
    expect(await row('Engine oil 15W-40')).not.toHaveClass('row-low');

    await userEvent.click(screen.getByRole('checkbox', { name: 'Low only' }));
    await waitFor(() => expect(screen.queryByText('Engine oil 15W-40')).not.toBeInTheDocument());
    expect(screen.getByText('Run capacitor 35 µF')).toBeInTheDocument();
    await userEvent.selectOptions(screen.getByLabelText('Store'), 'st-north');
    expect(await screen.findByText('Nothing is low')).toBeInTheDocument();
    await userEvent.selectOptions(screen.getByLabelText('Store'), '');

    await userEvent.click(await screen.findByRole('button', { name: 'Edit settings for BLT-A42 in HQ main store' }));
    await userEvent.clear(within(dialog()).getByLabelText(/Minimum level/));
    await userEvent.type(within(dialog()).getByLabelText(/Minimum level/), '2.5');
    await userEvent.click(within(dialog()).getByRole('button', { name: 'Save settings' }));
    expect(within(dialog()).getByText('This part is counted in whole units (each). Enter a whole number.')).toBeInTheDocument();
    await userEvent.clear(within(dialog()).getByLabelText(/Minimum level/));
    await userEvent.type(within(dialog()).getByLabelText(/Minimum level/), '2');
    await userEvent.clear(within(dialog()).getByLabelText('Bin'));
    await userEvent.type(within(dialog()).getByLabelText('Bin'), 'B-02');
    await userEvent.click(within(dialog()).getByRole('button', { name: 'Save settings' }));
    expect(await screen.findByText('Settings for BLT-A42 in HQ main store are saved.')).toBeInTheDocument();
    await waitFor(() => expect(screen.queryByText('V-belt A42')).not.toBeInTheDocument());
  });
});

describe('Inventory › Movements', () => {
  it('lists the ledger with signed changes and links, and filters by kind', async () => {
    renderWorkspace('/inventory/movements');
    const issued = await row('Filter change, AHU-04');
    expect(within(issued).getByText('−6 each')).toBeInTheDocument();
    expect(within(issued).getByRole('link', { name: 'WO-000001' })).toHaveAttribute('href', '/work-orders/wo1');
    expect(within(await row('Cylinder delivered')).getByText('+11.3 kg')).toBeInTheDocument();
    await userEvent.selectOptions(screen.getByLabelText('Kind'), 'adjust');
    await waitFor(() => expect(screen.queryByText('Cylinder delivered')).not.toBeInTheDocument());
    expect(screen.getByText('Stock count: one belt damaged')).toBeInTheDocument();
  });

  it('receives parts, and checks whole numbers for "each"', async () => {
    renderWorkspace('/inventory/movements');
    await userEvent.click(await screen.findByRole('button', { name: 'Receive' }));
    await userEvent.selectOptions(within(dialog()).getByLabelText(/Part/), 'p2');
    await userEvent.selectOptions(within(dialog()).getByLabelText(/Store/), 'st-hq');
    expect(await within(dialog()).findByText('HQ main store holds 3 each; 3 each available.')).toBeInTheDocument();
    await userEvent.type(within(dialog()).getByLabelText(/Quantity/), '1.5');
    await userEvent.click(within(dialog()).getByRole('button', { name: 'Receive' }));
    expect(within(dialog()).getByText('This part is counted in whole units (each). Enter a whole number.')).toBeInTheDocument();
    await userEvent.clear(within(dialog()).getByLabelText(/Quantity/));
    await userEvent.type(within(dialog()).getByLabelText(/Quantity/), '6');
    await userEvent.type(within(dialog()).getByLabelText('Note'), 'Delivery 5521');
    await userEvent.click(within(dialog()).getByRole('button', { name: 'Receive' }));
    expect(await screen.findByText('HQ main store now holds 9 each of BLT-A42.')).toBeInTheDocument();
    expect(within(await row('Delivery 5521')).getByText('+6 each')).toBeInTheDocument();
  });

  it('shows the server\'s sentence when issuing more than is free, and allows 3 decimals for kg', async () => {
    renderWorkspace('/inventory/movements');
    await userEvent.click(await screen.findByRole('button', { name: 'Issue' }));
    await userEvent.selectOptions(within(dialog()).getByLabelText(/Part/), 'p3');
    await userEvent.selectOptions(within(dialog()).getByLabelText(/Store/), 'st-tb');
    await userEvent.type(within(dialog()).getByLabelText(/Quantity/), '1.2345');
    await userEvent.click(within(dialog()).getByRole('button', { name: 'Issue' }));
    expect(within(dialog()).getByText('Use up to 3 decimal places.')).toBeInTheDocument();
    await userEvent.clear(within(dialog()).getByLabelText(/Quantity/));
    await userEvent.type(within(dialog()).getByLabelText(/Quantity/), '7');
    await userEvent.click(within(dialog()).getByRole('button', { name: 'Issue' }));
    expect(await within(dialog()).findByText('Only 6.5 kg of REF-R410A are free in Tower B plant room cage; 2 kg are reserved for work orders.')).toBeInTheDocument();
    await userEvent.clear(within(dialog()).getByLabelText(/Quantity/));
    await userEvent.type(within(dialog()).getByLabelText(/Quantity/), '1.25');
    await userEvent.selectOptions(within(dialog()).getByLabelText('Work order'), 'wo3');
    await userEvent.click(within(dialog()).getByRole('button', { name: 'Issue' }));
    expect(await screen.findByText('Tower B plant room cage now holds 7.25 kg of REF-R410A.')).toBeInTheDocument();
  });

  it('adjusts by a count with a reason, and transfers between stores', async () => {
    const { inventory } = renderWorkspace('/inventory/movements');
    await userEvent.click(await screen.findByRole('button', { name: 'Adjust' }));
    await userEvent.selectOptions(within(dialog()).getByLabelText(/Part/), 'p1');
    await userEvent.selectOptions(within(dialog()).getByLabelText(/Store/), 'st-hq');
    await userEvent.type(within(dialog()).getByLabelText(/Counted on the shelf/), '22');
    await userEvent.click(within(dialog()).getByRole('button', { name: 'Adjust' }));
    expect(within(dialog()).getByText('Say why, e.g. "Stock count" or "Damaged".')).toBeInTheDocument();
    await userEvent.type(within(dialog()).getByLabelText(/Reason/), 'Stock count');
    await userEvent.click(within(dialog()).getByRole('button', { name: 'Adjust' }));
    expect(await screen.findByText('HQ main store now holds 22 each of FLT-2020.')).toBeInTheDocument();
    expect(inventory.adjust).toHaveBeenCalledWith({ storeId: 'st-hq', partId: 'p1', countedQuantity: 22, change: null, reason: 'Stock count' });

    await userEvent.click(screen.getByRole('button', { name: 'Transfer' }));
    await userEvent.selectOptions(within(dialog()).getByLabelText(/Part/), 'p1');
    await userEvent.selectOptions(within(dialog()).getByLabelText(/From store/), 'st-hq');
    await userEvent.selectOptions(within(dialog()).getByLabelText(/To store/), 'st-tb');
    await userEvent.type(within(dialog()).getByLabelText(/Quantity/), '5');
    await userEvent.click(within(dialog()).getByRole('button', { name: 'Transfer' }));
    expect(await screen.findByText('HQ main store now holds 17 each of FLT-2020. Tower B plant room cage now holds 11 each of FLT-2020.')).toBeInTheDocument();
  });

  it('says why stock can\'t be moved without inventory.manage', async () => {
    renderWorkspace('/inventory/movements', { api: withPermissions(['inventory.read']) });
    expect(await screen.findByRole('button', { name: 'Receive' })).toHaveAttribute('aria-disabled', 'true');
    expect(screen.getAllByText('You need the inventory.manage permission to move stock. Ask an Admin.').length).toBeGreaterThan(0);
  });
});

describe('Inventory › Purchase requests', () => {
  it('lists requests, filters by status, and raises a new draft with lines', async () => {
    renderWorkspace('/inventory/purchases');
    expect(within(await row('PR-000001')).getByText('Draft')).toBeInTheDocument();
    expect(within(await row('PR-000003')).getByText('620.00')).toBeInTheDocument();
    await userEvent.selectOptions(screen.getByLabelText('Status'), 'submitted');
    await waitFor(() => expect(screen.queryByText('PR-000001')).not.toBeInTheDocument());
    expect(screen.getByText('PR-000002')).toBeInTheDocument();

    await userEvent.click(screen.getByRole('button', { name: /New request/ }));
    await userEvent.click(within(dialog()).getByRole('button', { name: 'Save draft' }));
    expect(within(dialog()).getByText('Choose the store the parts go to.')).toBeInTheDocument();
    expect(within(dialog()).getByText('Choose a part.')).toBeInTheDocument();
    await userEvent.selectOptions(within(dialog()).getByLabelText(/For store/), 'st-hq');
    await userEvent.selectOptions(within(dialog()).getByLabelText('Part 1'), 'p1');
    await userEvent.type(within(dialog()).getByLabelText(/Quantity/), '20');
    expect(within(dialog()).getByText('250.00')).toBeInTheDocument();
    await userEvent.click(within(dialog()).getByRole('button', { name: 'Save draft' }));
    expect(await screen.findByRole('heading', { name: /PR-000004/ })).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Submit for approval' })).toBeInTheDocument();
  });

  it('submits, approves and receives, with each unavailable step explained', async () => {
    const { inventory } = renderWorkspace('/inventory/purchases/pr1');
    await screen.findByRole('heading', { name: /PR-000001/ });
    expect(screen.getByRole('button', { name: 'Approve' })).toHaveAttribute('aria-disabled', 'true');
    expect(screen.getByText('Only a submitted request can be approved.')).toBeInTheDocument();
    await userEvent.click(screen.getByRole('button', { name: 'Submit for approval' }));
    expect(await screen.findByText('PR-000001 is submitted.')).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Edit' })).toHaveAttribute('aria-disabled', 'true');
    expect(screen.getByText('PR-000001 is submitted; only drafts can be changed.')).toBeInTheDocument();
    await userEvent.click(screen.getByRole('button', { name: 'Approve' }));
    expect(await screen.findByText('PR-000001 is approved.')).toBeInTheDocument();
    await userEvent.click(screen.getByRole('button', { name: 'Mark received' }));
    expect(await screen.findByText('PR-000001 is received; the parts are in HQ main store.')).toBeInTheDocument();
    expect(inventory.actOnPurchase).toHaveBeenLastCalledWith('pr1', 'receive');
  });

  it('rejects with a reason, and shows the reason afterwards', async () => {
    renderWorkspace('/inventory/purchases/pr2');
    await userEvent.click(await screen.findByRole('button', { name: 'Reject' }));
    await userEvent.click(within(dialog()).getByRole('button', { name: 'Reject request' }));
    expect(within(dialog()).getByText('Say why, so the requester can fix it.')).toBeInTheDocument();
    await userEvent.type(within(dialog()).getByLabelText(/Reason/), 'Order from the framework supplier instead.');
    await userEvent.click(within(dialog()).getByRole('button', { name: 'Reject request' }));
    expect(await screen.findByText(/Rejected by Mona Haddad: Order from the framework supplier instead./)).toBeInTheDocument();
  });
});

describe('Parts on a work order', () => {
  it('lists planned and issued lines, and explains why issued ones cannot change', async () => {
    renderWorkspace('/work-orders/wo3');
    const card = await screen.findByRole('region', { name: 'Parts' });
    const rows = await within(card).findAllByRole('row');
    expect(rows).toHaveLength(3);
    expect(within(rows[1]!).getByText('Planned')).toBeInTheDocument();
    expect(within(rows[2]!).getByText('Issued')).toBeInTheDocument();
    expect(within(rows[2]!).getByText('2.8 kg')).toBeInTheDocument();
    expect(within(rows[2]!).getByRole('button', { name: 'Remove REF-R410A' })).toHaveAttribute('aria-disabled', 'true');
    expect(within(card).getAllByText('These parts were issued. Return any unused ones from Movements.').length).toBeGreaterThan(0);
  });

  it('plans a part from a store showing what is available, and shows the server\'s sentence when too few are free', async () => {
    const { inventory } = renderWorkspace('/work-orders/wo2');
    const card = await screen.findByRole('region', { name: 'Parts' });
    await within(card).findByText('CAP-35');
    await userEvent.click(within(card).getByRole('button', { name: /Plan a part/ }));
    await userEvent.selectOptions(within(dialog()).getByLabelText(/Part/), 'p1');
    const store = within(dialog()).getByLabelText(/From store/);
    await waitFor(() => expect(within(store).getByRole('option', { name: 'Tower B plant room cage · 6 each available' })).toBeInTheDocument());
    expect(within(store).getAllByRole('option')[1]).toHaveTextContent('Tower B plant room cage');
    await userEvent.selectOptions(store, 'st-tb');
    await userEvent.type(within(dialog()).getByLabelText(/Quantity/), '8');
    await userEvent.click(within(dialog()).getByRole('button', { name: 'Plan part' }));
    expect(await within(dialog()).findByText('Only 6 each of FLT-2020 are free in Tower B plant room cage.')).toBeInTheDocument();
    await userEvent.clear(within(dialog()).getByLabelText(/Quantity/));
    await userEvent.type(within(dialog()).getByLabelText(/Quantity/), '4');
    await userEvent.click(within(dialog()).getByRole('button', { name: 'Plan part' }));
    expect(await within(card).findByText('4 each of FLT-2020 is planned and kept aside.')).toBeInTheDocument();
    expect(inventory.planPart).toHaveBeenLastCalledWith('wo2', { partId: 'p1', storeId: 'st-tb', quantity: 4 });
  });

  it('records use, which issues the part, and removes a planned line', async () => {
    renderWorkspace('/work-orders/wo3');
    const card = await screen.findByRole('region', { name: 'Parts' });
    const planned = (await within(card).findAllByRole('row'))[1]!;
    await userEvent.click(within(planned).getByRole('button', { name: 'Record use of REF-R410A' }));
    await userEvent.clear(within(dialog()).getByLabelText(/Used/));
    await userEvent.type(within(dialog()).getByLabelText(/Used/), '1.5');
    await userEvent.click(within(dialog()).getByRole('button', { name: 'Record use' }));
    expect(await within(card).findByText('1.5 kg of REF-R410A is issued from Tower B plant room cage.')).toBeInTheDocument();
    expect(within(card).queryByText('Planned', { selector: '.pill, span' })).not.toBeInTheDocument();
  });

  it('removes a planned line, and says why parts cannot be planned on finished work', async () => {
    renderWorkspace('/work-orders/wo2');
    const card = await screen.findByRole('region', { name: 'Parts' });
    await userEvent.click(await within(card).findByRole('button', { name: 'Remove CAP-35' }));
    expect(await within(card).findByText('CAP-35 was removed; its reservation is released.')).toBeInTheDocument();
    expect(within(card).getByText('No parts planned')).toBeInTheDocument();
  });

  it('explains why a finished work order takes no parts', async () => {
    renderWorkspace('/work-orders/wo5');
    const card = await screen.findByRole('region', { name: 'Parts' });
    await waitFor(() => expect(within(card).getByRole('button', { name: /Plan a part/ })).toHaveAttribute('aria-disabled', 'true'));
    expect(within(card).getByRole('button', { name: /Plan a part/ })).toHaveAccessibleDescription('WO-000005 is finished, so parts can\'t be planned on it.');
  });
});

describe('Low stock in the bell', () => {
  it('shows a low_stock notification and opens the stock view filtered to low', async () => {
    renderWorkspace('/dashboard');
    await userEvent.click(await screen.findByRole('button', { name: /^Notifications/ }));
    const item = screen.getByRole('button', { name: /V-belt A42 is low in HQ main store/ });
    expect(within(item).getByText('Low stock')).toBeInTheDocument();
    await userEvent.click(item);
    expect(await screen.findByRole('heading', { name: 'Stock' })).toBeInTheDocument();
    expect(screen.getByRole('checkbox', { name: 'Low only' })).toBeChecked();
  });
});
