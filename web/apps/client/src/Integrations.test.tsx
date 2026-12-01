import { screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { describe, expect, it, vi } from 'vitest';
import { ApiError } from '../../../shared/api/http';
import { createDemoAccessApi } from './api/demo';
import { covers, eventGroups } from './api/integration';
import { renderWorkspace } from './test-utils';

const keys = () => screen.findByRole('region', { name: 'API keys' });
const hooks = () => screen.findByRole('region', { name: 'Webhooks' });
const dialog = () => screen.getByRole('dialog');
const row = (within_: HTMLElement, text: string) => within(within_).getByText(text).closest('tr')!;

describe('Settings › Integrations › API keys', () => {
  it('lists keys with hint, permissions, sites, status, last use and expiry, and explains how to call the API', async () => {
    renderWorkspace('/settings/integrations');
    const card = await keys();
    const erp = (await within(card).findByText('ERP sync')).closest('tr')!;
    expect(within(erp).getByText('…7f3a')).toBeInTheDocument();
    expect(within(erp).getByText('All sites')).toBeInTheDocument();
    expect(within(erp).getByText('Active')).toBeInTheDocument();
    expect(within(erp).getByText('No expiry')).toBeInTheDocument();
    const bms = row(card, 'Tower B BMS');
    expect(within(bms).getByText('Tower B')).toBeInTheDocument();
    expect(within(bms).getByText('Never')).toBeInTheDocument();
    const old = row(card, 'Old spreadsheet bot');
    expect(within(old).getByRole('button', { name: 'Revoke Old spreadsheet bot' })).toHaveAttribute('aria-disabled', 'true');
    expect(within(old).getByText('Old spreadsheet bot is already revoked.')).toBeInTheDocument();
    expect(within(card).getByText(/Authorization: ApiKey ik_…/)).toBeInTheDocument();
    expect(within(card).getByText(/up to 600 requests a minute/)).toBeInTheDocument();
  });

  it('creates a key and shows it once, with Copy and "I\'ve saved it"', async () => {
    const { integration } = renderWorkspace('/settings/integrations');
    await userEvent.click(within(await keys()).getByRole('button', { name: /New API key/ }));
    await userEvent.click(within(dialog()).getByRole('button', { name: 'Create key' }));
    expect(within(dialog()).getByText('Choose at least one permission.')).toBeInTheDocument();
    await userEvent.type(within(dialog()).getByLabelText(/Name/), 'Power BI');
    await userEvent.click(await within(dialog()).findByRole('checkbox', { name: /View reports/ }));
    await userEvent.click(within(dialog()).getByRole('checkbox', { name: 'North depot' }));
    await userEvent.click(within(dialog()).getByRole('button', { name: 'Create key' }));
    expect(await screen.findByRole('heading', { name: 'Power BI is ready' })).toBeInTheDocument();
    expect(screen.getByText(/This is the only time it's shown./)).toBeInTheDocument();
    const value = screen.getByLabelText('API key') as HTMLInputElement;
    expect(value.value).toMatch(/^ik_/);
    expect(within(dialog()).getByRole('button', { name: 'Copy' })).toBeInTheDocument();
    expect(integration.createApiKey).toHaveBeenCalledWith({ name: 'Power BI', scopes: ['reports.view'], siteIds: ['north'], expiresAt: null });
    await userEvent.click(screen.getByRole('button', { name: "I've saved it" }));
    expect(await screen.findByText('Power BI was created.')).toBeInTheDocument();
    expect(screen.queryByDisplayValue(value.value)).not.toBeInTheDocument();
    expect(within(await keys()).getByText('Power BI')).toBeInTheDocument();
  });

  it('rotates after confirming and shows the new key once; revokes after confirming', async () => {
    renderWorkspace('/settings/integrations');
    const card = await keys();
    await userEvent.click(await within(card).findByRole('button', { name: 'Rotate ERP sync' }));
    expect(within(dialog()).getByText(/The old key stops working/)).toBeInTheDocument();
    await userEvent.click(within(dialog()).getByRole('button', { name: 'Rotate key' }));
    expect(await screen.findByRole('heading', { name: 'New key for ERP sync' })).toBeInTheDocument();
    await userEvent.click(screen.getByRole('button', { name: "I've saved it" }));
    expect(await screen.findByText('ERP sync was rotated.')).toBeInTheDocument();

    await userEvent.click(within(card).getByRole('button', { name: 'Revoke Tower B BMS' }));
    await userEvent.click(within(dialog()).getByRole('button', { name: 'Revoke key' }));
    expect(await screen.findByText('Tower B BMS is revoked. Requests with it are refused from now on.')).toBeInTheDocument();
    await waitFor(() => expect(within(row(card, 'Tower B BMS')).getByText('Revoked')).toBeInTheDocument());
  });

  it('shows a load error with Try again, and an empty state', async () => {
    const apiKeys = vi.fn().mockRejectedValueOnce(new ApiError(503, 'Integration is down.')).mockResolvedValue([]);
    renderWorkspace('/settings/integrations', { assets: { integration: { apiKeys } } });
    expect(await screen.findByText(/API keys didn't load: Integration is down./)).toBeInTheDocument();
    await userEvent.click(screen.getByRole('button', { name: 'Try again' }));
    expect(await screen.findByText('No API keys yet')).toBeInTheDocument();
  });
});

describe('Settings › Integrations › Webhooks', () => {
  it('groups events and covers whole groups with prefix.*', () => {
    expect(eventGroups(['asset.created', 'asset.changed', 'stock.low']).map((g) => g.prefix)).toEqual(['asset', 'stock']);
    expect(covers(['purchase_request.*'], 'purchase_request.approved')).toBe(true);
    expect(covers(['purchase_request.*'], 'purchase.approved')).toBe(false);
  });

  it('lists webhooks with their events and why one was turned off', async () => {
    renderWorkspace('/settings/integrations');
    const card = await hooks();
    expect(await within(card).findByText('purchase_request.*, stock.low')).toBeInTheDocument();
    const teams = row(card, 'Teams channel');
    expect(within(teams).getByText(/Turned off after 20 failed deliveries in a row/)).toBeInTheDocument();
    expect(within(teams).getByRole('button', { name: 'Ping Teams channel' })).toHaveAttribute('aria-disabled', 'true');
    expect(within(card).getByText(/HMAC-SHA256\(secret, "\{t\}.\{raw request body\}"\)/)).toBeInTheDocument();
  });

  it('adds a webhook with a whole event group, checks https, and shows the secret once', async () => {
    const { integration } = renderWorkspace('/settings/integrations');
    await userEvent.click(within(await hooks()).getByRole('button', { name: /New webhook/ }));
    await userEvent.type(within(dialog()).getByLabelText(/Name/), 'Data lake');
    await userEvent.clear(within(dialog()).getByLabelText(/URL/));
    await userEvent.type(within(dialog()).getByLabelText(/URL/), 'http://lake.example.com/in');
    await userEvent.click(await within(dialog()).findByRole('checkbox', { name: /All purchase request events/ }));
    expect(within(dialog()).getByRole('checkbox', { name: 'purchase_request.approved' })).toBeChecked();
    expect(within(dialog()).getByRole('checkbox', { name: 'purchase_request.approved' })).toBeDisabled();
    await userEvent.click(within(dialog()).getByRole('checkbox', { name: 'asset.created' }));
    await userEvent.click(within(dialog()).getByRole('button', { name: 'Add webhook' }));
    expect(within(dialog()).getByText('Enter the full https:// address, e.g. https://example.com/hooks/inventra.')).toBeInTheDocument();
    await userEvent.clear(within(dialog()).getByLabelText(/URL/));
    await userEvent.type(within(dialog()).getByLabelText(/URL/), 'https://lake.example.com/in');
    await userEvent.click(within(dialog()).getByRole('button', { name: 'Add webhook' }));
    expect(await screen.findByRole('heading', { name: 'Data lake is ready' })).toBeInTheDocument();
    expect((screen.getByLabelText('Signing secret') as HTMLInputElement).value).toMatch(/^whsec_/);
    expect(integration.createWebhook).toHaveBeenCalledWith({ name: 'Data lake', url: 'https://lake.example.com/in', events: ['purchase_request.*', 'asset.created'], active: true });
    await userEvent.click(screen.getByRole('button', { name: "I've saved it" }));
    expect(await screen.findByText('Data lake was added.')).toBeInTheDocument();
  });

  it('turns a webhook off and on, pings it, makes a new secret and deletes it', async () => {
    const { integration } = renderWorkspace('/settings/integrations');
    const card = await hooks();
    await userEvent.click(await within(card).findByRole('button', { name: 'Ping Purchasing system' }));
    expect(await screen.findByText('A ping is on its way to Purchasing system. See the result in its deliveries.')).toBeInTheDocument();
    await userEvent.click(within(card).getByRole('button', { name: 'Turn on Teams channel' }));
    expect(await screen.findByText('Teams channel is on again.')).toBeInTheDocument();
    expect(integration.updateWebhook).toHaveBeenCalledWith('w2', expect.objectContaining({ active: true }));
    await userEvent.click(within(card).getByRole('button', { name: 'New secret for Purchasing system' }));
    await userEvent.click(within(dialog()).getByRole('button', { name: 'Make a new secret' }));
    expect(await screen.findByRole('heading', { name: 'New secret for Purchasing system' })).toBeInTheDocument();
    await userEvent.click(screen.getByRole('button', { name: "I've saved it" }));
    await userEvent.click(within(card).getByRole('button', { name: 'Delete Teams channel' }));
    await userEvent.click(within(dialog()).getByRole('button', { name: 'Delete webhook' }));
    expect(await screen.findByText('Teams channel was deleted.')).toBeInTheDocument();
    await waitFor(() => expect(within(card).queryByText('Teams channel')).not.toBeInTheDocument());
  });

  it('shows the delivery log with status, attempts, last answer and payload, and resends', async () => {
    const { integration } = renderWorkspace('/settings/integrations/webhooks/w1');
    expect(await screen.findByRole('heading', { name: 'Purchasing system' })).toBeInTheDocument();
    const failed = (await screen.findByText('stock.low')).closest('tr')!;
    expect(within(failed).getByText('Failed')).toBeInTheDocument();
    expect(within(failed).getByText('HTTP 500')).toBeInTheDocument();
    expect(within(failed).getByText('6')).toBeInTheDocument();
    await userEvent.click(within(failed).getByRole('button', { name: 'Show the payload of stock.low' }));
    expect(screen.getByLabelText('Payload of stock.low')).toHaveTextContent('"partNumber": "BLT-A42"');
    await userEvent.click(within(failed).getByRole('button', { name: 'Resend stock.low' }));
    expect(await screen.findByText('stock.low is queued to send again.')).toBeInTheDocument();
    expect(integration.resend).toHaveBeenCalledWith('w1', 'd3');
    expect(await screen.findAllByText('Resent')).toHaveLength(1);
  });

  it('greys out resend while a webhook is off', async () => {
    renderWorkspace('/settings/integrations/webhooks/w2');
    expect(await screen.findByText('Nothing sent yet')).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Send a ping' })).toHaveAttribute('aria-disabled', 'true');
  });
});

describe('Integrations permission', () => {
  it('hides the menu item and explains the page without integrations.manage', async () => {
    const base = createDemoAccessApi();
    const me = vi.fn(async () => ({ ...(await base.me()), permissions: ['assets.read', 'settings.manage'] }));
    renderWorkspace('/settings/integrations', { api: { me } });
    expect(await screen.findByText('You need the integrations.manage permission to manage API keys and webhooks. Ask an Admin.')).toBeInTheDocument();
    const nav = screen.getByRole('navigation', { name: 'Settings' });
    expect(within(nav).queryByText('Integrations')).not.toBeInTheDocument();
  });
});
