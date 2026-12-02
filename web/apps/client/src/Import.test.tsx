import { screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { ApiError } from '../../../shared/api/http';
import { createDemoAccessApi } from './api/demo';
import { renderWorkspace } from './test-utils';

const saved: string[] = [];
beforeEach(() => {
  saved.length = 0;
  vi.stubGlobal('URL', Object.assign(URL, { createObjectURL: vi.fn(() => 'blob:x'), revokeObjectURL: vi.fn() }));
  vi.spyOn(HTMLAnchorElement.prototype, 'click').mockImplementation(function (this: HTMLAnchorElement) { saved.push(this.download); });
});
afterEach(() => vi.restoreAllMocks());

const csv = (text: string, name = 'chillers.csv') => new File([text], name, { type: 'text/csv' });
const GOOD = 'name,status,site,capacity_kw\nChiller CH-9,in_service,TWB,350\nChiller CH-10,service_due,HQ,400\n';
const BAD = 'name,status,site,capacity_kw,colour\nChiller CH-9,in_service,TWB,350,blue\n,broken,XYZ,lots,red\nChiller CH-11,in_service,HQ,300,green\n';

async function upload(file: File) {
  await userEvent.upload(screen.getByLabelText('File'), file);
  await userEvent.click(screen.getByRole('button', { name: 'Upload and check' }));
}

describe('Asset import', () => {
  it('opens from the register with the filtered type, and downloads its template', async () => {
    renderWorkspace('/assets?type=t-hvac');
    await userEvent.click(await screen.findByRole('button', { name: 'Import' }));
    expect(await screen.findByRole('heading', { name: 'Import assets' })).toBeInTheDocument();
    expect(screen.getByLabelText('Asset type')).toHaveValue('t-hvac');
    await userEvent.click(screen.getByRole('button', { name: 'Download the HVAC unit import template as XLSX' }));
    await waitFor(() => expect(saved).toEqual(['hvac-unit-import.xlsx']));
  });

  it('asks for a type and a file first, and checks the size before sending', async () => {
    const { imports } = renderWorkspace('/assets/import');
    const send = await screen.findByRole('button', { name: 'Upload and check' });
    expect(send).toHaveAttribute('aria-disabled', 'true');
    expect(screen.getAllByText('Choose an asset type first.').length).toBeGreaterThan(0);
    await screen.findByRole('option', { name: 'HVAC unit' });
    await userEvent.selectOptions(screen.getByLabelText('Asset type'), 't-hvac');
    expect(screen.getAllByText('Choose a file to upload.').length).toBeGreaterThan(0);
    const big = csv('name\n');
    Object.defineProperty(big, 'size', { value: 11 * 1024 * 1024 });
    await userEvent.upload(screen.getByLabelText('File'), big);
    expect(screen.getAllByText('chillers.csv is 11 MB; the limit is 10 MB. Split it into smaller files.').length).toBeGreaterThan(0);
    expect(imports.upload).not.toHaveBeenCalled();
    expect(screen.getByText(/CSV or XLSX, up to 10 MB and 5,000 rows./)).toBeInTheDocument();
  });

  it('previews rows with per-cell errors and unknown columns, and refuses to commit with the reason', async () => {
    renderWorkspace('/assets/import?type=t-hvac');
    await screen.findByRole('heading', { name: 'Import assets' });
    await upload(csv(BAD));
    expect(await screen.findByText('3 rows: 2 ready, 1 with errors')).toBeInTheDocument();
    expect(screen.getByText(/These columns aren't fields of HVAC unit and will be ignored: colour./)).toBeInTheDocument();
    const bad = screen.getByText('Give each asset a name.').closest('tr')!;
    expect(within(bad).getByText('No site has the code XYZ. Use one of HQ, TWB, NDP, WH1.')).toBeInTheDocument();
    expect(within(bad).getByText('Enter a number, e.g. 350.')).toBeInTheDocument();
    expect(within(bad).getByText('lots').closest('td')).toHaveClass('cell-invalid');
    await userEvent.click(screen.getByRole('checkbox', { name: 'Show only rows with errors' }));
    expect(screen.queryByText('Chiller CH-11')).not.toBeInTheDocument();
    const create = screen.getByRole('button', { name: 'Create 2 assets' });
    expect(create).toHaveAttribute('aria-disabled', 'true');
    expect(screen.getAllByText('Fix the 1 row with errors in your file, then upload it again. Nothing is created until every row is valid.').length).toBeGreaterThan(0);
    await userEvent.click(screen.getByRole('button', { name: 'Choose another file' }));
    expect(screen.getByRole('button', { name: 'Upload and check' })).toBeInTheDocument();
  });

  it('commits a clean file and links to the register filtered by type', async () => {
    const { imports } = renderWorkspace('/assets/import?type=t-hvac');
    await screen.findByRole('heading', { name: 'Import assets' });
    await upload(csv(GOOD));
    await userEvent.click(await screen.findByRole('button', { name: 'Create 2 assets' }));
    expect(await screen.findByText('2 HVAC unit assets were added')).toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'View them in the register' })).toHaveAttribute('href', '/assets?type=t-hvac');
    expect(imports.upload).toHaveBeenCalledWith('t-hvac', expect.any(File));
  });

  it('shows the server\'s sentences: a file error under the field and a 409 on commit', async () => {
    const upload409 = vi.fn().mockRejectedValueOnce(new ApiError(400, 'Fix the highlighted fields and try again.', { file: ['The file has more than 5,000 rows. Split it into smaller files.'] }));
    renderWorkspace('/assets/import?type=t-hvac', { assets: { imports: { upload: upload409 } } });
    await screen.findByRole('heading', { name: 'Import assets' });
    await upload(csv(GOOD));
    expect(await screen.findByText('The file has more than 5,000 rows. Split it into smaller files.', { selector: '.field-error' })).toBeInTheDocument();
  });

  it('shows a 409 from commit as written', async () => {
    const commit = vi.fn().mockRejectedValue(new ApiError(409, 'Your plan allows 2,000 assets and 1,999 are in use. This import would add 2. Retire assets or ask your Owner about a bigger plan.'));
    renderWorkspace('/assets/import?type=t-hvac', { assets: { imports: { commit } } });
    await screen.findByRole('heading', { name: 'Import assets' });
    await upload(csv(GOOD));
    await userEvent.click(await screen.findByRole('button', { name: 'Create 2 assets' }));
    expect(await screen.findByText(/This import would add 2. Retire assets or ask your Owner about a bigger plan./)).toBeInTheDocument();
  });

  it('says why import is off without assets.write', async () => {
    const base = createDemoAccessApi();
    const me = vi.fn(async () => {
      const m = await base.me();
      return { ...m, permissions: ['assets.read'], roles: m.roles.map((r) => ({ ...r, kind: 'custom' as const, permissions: ['assets.read'] })) };
    });
    renderWorkspace('/assets', { api: { me } });
    expect(await screen.findByRole('button', { name: 'Import' })).toHaveAttribute('aria-disabled', 'true');
    expect(screen.getAllByText('You need the assets.write permission at one or more sites to import assets. Ask an Admin.').length).toBeGreaterThan(0);
  });
});
