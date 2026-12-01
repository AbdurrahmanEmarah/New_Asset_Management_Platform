import { screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { ApiError } from '../../../shared/api/http';
import { DISMISSED_KEY } from './api/announcements';
import { createDemoAccessApi } from './api/demo';
import { createDemoBranding } from './api/demoBranding';
import { renderWorkspace } from './test-utils';

const logo = { url: 'blob:logo-1', expiresAt: '2026-12-01T09:05:00Z', contentType: 'image/png', sizeBytes: 20480, revision: 1, uploadedAt: '2026-11-30T09:00:00Z', uploadedByName: 'Mona Haddad' };
const topbar = () => screen.getByRole('banner');

beforeEach(() => {
  window.localStorage.clear();
  vi.stubGlobal('URL', Object.assign(URL, { createObjectURL: vi.fn(() => 'blob:preview'), revokeObjectURL: vi.fn() }));
});
afterEach(() => vi.restoreAllMocks());

const notOwner = () => {
  const base = createDemoAccessApi();
  return { me: vi.fn(async () => ({ ...(await base.me()), isOwner: false })) };
};

describe('Branding in the top bar', () => {
  it('shows the display name and the logo from its signed link', async () => {
    const { documents } = renderWorkspace('/dashboard', { branding: createDemoBranding({ customDisplayName: 'Gulf FM', logo }) });
    expect(await within(await screen.findByRole('banner')).findByText('Gulf FM')).toBeInTheDocument();
    await waitFor(() => expect(topbar().querySelector('img.topbar-logo')).toHaveAttribute('src', 'blob:logo-1'));
    expect(documents.logo).toHaveBeenCalledTimes(1);
  });

  it('shows the company name and the Inventra mark without branding, and asks for no logo', async () => {
    const { documents } = renderWorkspace('/dashboard');
    expect(await within(await screen.findByRole('banner')).findByText('Gulf Facilities Co.')).toBeInTheDocument();
    expect(topbar().querySelector('img.topbar-logo')).toBeNull();
    expect(documents.logo).not.toHaveBeenCalled();
  });

  it('applies the company default theme when the person\'s own is "system"', async () => {
    renderWorkspace('/dashboard', { branding: createDemoBranding({ defaultTheme: 'dark' }) });
    await screen.findByRole('heading', { name: 'Dashboard' });
    await waitFor(() => expect(document.documentElement.dataset.theme).toBe('dark'));
  });
});

describe('Settings › Company profile', () => {
  it('lets the Owner change the display name and default theme, and the top bar follows', async () => {
    const { api } = renderWorkspace('/settings/company');
    const save = await screen.findByRole('button', { name: 'Save profile' });
    expect(save).toHaveAttribute('aria-disabled', 'true');
    expect(screen.getByText('Nothing has changed yet.')).toBeInTheDocument();
    await userEvent.type(screen.getByLabelText('Display name'), 'Gulf FM');
    await userEvent.selectOptions(screen.getByLabelText('Default theme'), 'dark');
    await userEvent.click(save);
    expect(await screen.findByText('The company profile is saved.')).toBeInTheDocument();
    expect(api.updateBranding).toHaveBeenCalledWith({ displayName: 'Gulf FM', defaultTheme: 'dark' });
    expect(await within(topbar()).findByText('Gulf FM')).toBeInTheDocument();
  });

  it('uploads a logo after checking type and size, previews it, and removes it', async () => {
    const { documents } = renderWorkspace('/settings/company');
    const input = await screen.findByLabelText('Choose an image');
    await userEvent.upload(input, new File(['x'], 'logo.gif', { type: 'image/gif' }), { applyAccept: false });
    expect(screen.getAllByText('Use a PNG, JPEG or WebP image.').length).toBeGreaterThan(0);
    const big = new File(['x'], 'big.png', { type: 'image/png' });
    Object.defineProperty(big, 'size', { value: 2 * 1024 * 1024 });
    await userEvent.upload(input, big);
    expect(screen.getAllByText('big.png is 2 MB; the logo must be 1 MB or smaller.').length).toBeGreaterThan(0);
    await userEvent.upload(input, new File(['png'], 'gulf.png', { type: 'image/png' }));
    expect(screen.getByText('Preview of gulf.png. Upload it to use it.')).toBeInTheDocument();
    await userEvent.click(screen.getByRole('button', { name: 'Upload logo' }));
    expect(await screen.findByText(/The new logo is in place./)).toBeInTheDocument();
    expect(documents.uploadLogo).toHaveBeenCalledWith(expect.any(File));
    await waitFor(() => expect(topbar().querySelector('img.topbar-logo')).not.toBeNull());

    await userEvent.click(screen.getByRole('button', { name: 'Remove logo' }));
    await userEvent.click(within(screen.getByRole('dialog')).getByRole('button', { name: 'Remove logo' }));
    expect(await screen.findByText(/The logo is removed./)).toBeInTheDocument();
    await waitFor(() => expect(topbar().querySelector('img.topbar-logo')).toBeNull());
  });

  it('shows the profile read-only, with the reason, to people who aren\'t the Owner', async () => {
    renderWorkspace('/settings/company', { api: notOwner() });
    expect(await screen.findByText(/Only the Owner can change the company profile./, { selector: '.notice *, .notice' })).toBeInTheDocument();
    expect(await screen.findByLabelText('Display name')).toBeDisabled();
    expect(screen.getByRole('button', { name: 'Save profile' })).toHaveAttribute('aria-disabled', 'true');
    expect(screen.getByRole('button', { name: 'Remove logo' })).toHaveAttribute('aria-disabled', 'true');
  });

  it('shows a load error with Try again, and a field error from the server', async () => {
    const branding = vi.fn().mockRejectedValueOnce(new ApiError(503, 'Access is down.')).mockResolvedValue({ displayName: 'Gulf Facilities Co.', customDisplayName: null, defaultTheme: 'system', logoUrl: null, logoRevision: null });
    const updateBranding = vi.fn().mockRejectedValue(new ApiError(400, 'Fix the highlighted fields and try again.', { displayName: ['Use 80 characters or fewer.'] }));
    renderWorkspace('/settings/company', { api: { branding, updateBranding } });
    expect(await screen.findByText(/The company profile didn't load: Access is down./)).toBeInTheDocument();
    await userEvent.click(screen.getByRole('button', { name: 'Try again' }));
    await userEvent.type(await screen.findByLabelText('Display name'), 'X');
    await userEvent.click(screen.getByRole('button', { name: 'Save profile' }));
    expect(await screen.findByText('Use 80 characters or fewer.')).toBeInTheDocument();
  });
});

describe('Announcements banner', () => {
  it('shows warnings first, and remembers a dismissal in this browser', async () => {
    renderWorkspace('/dashboard');
    const region = await screen.findByRole('region', { name: 'Announcements' });
    const notes = within(region).getAllByText(/Planned maintenance on Saturday|New: reports and exports/);
    expect(notes[0]).toHaveTextContent('Planned maintenance on Saturday');
    await userEvent.click(within(region).getByRole('button', { name: 'Dismiss: Planned maintenance on Saturday' }));
    expect(within(region).queryByText('Planned maintenance on Saturday')).not.toBeInTheDocument();
    expect(JSON.parse(window.localStorage.getItem(DISMISSED_KEY)!)).toEqual(['an1']);
  });

  it('keeps dismissed ones hidden next time, and shows nothing when there are none', async () => {
    window.localStorage.setItem(DISMISSED_KEY, JSON.stringify(['an1', 'an2']));
    const { announcements } = renderWorkspace('/dashboard');
    await screen.findByRole('heading', { name: 'Dashboard' });
    await waitFor(() => expect(announcements.current).toHaveBeenCalled());
    expect(screen.queryByRole('region', { name: 'Announcements' })).not.toBeInTheDocument();
  });

  it('still works when browser storage is blocked', async () => {
    vi.spyOn(Storage.prototype, 'getItem').mockImplementation(() => { throw new Error('blocked'); });
    vi.spyOn(Storage.prototype, 'setItem').mockImplementation(() => { throw new Error('blocked'); });
    renderWorkspace('/dashboard');
    const region = await screen.findByRole('region', { name: 'Announcements' });
    await userEvent.click(within(region).getByRole('button', { name: 'Dismiss: New: reports and exports' }));
    expect(within(region).queryByText('New: reports and exports')).not.toBeInTheDocument();
  });

  it('asks for the client\'s announcements by id under a support pass', async () => {
    const base = createDemoAccessApi();
    const me = vi.fn(async () => ({ ...(await base.me()), supportSession: { passId: 'p1', access: 'read' as const, expiresAt: '2026-12-01T12:30:00Z' } }));
    const { announcements } = renderWorkspace('/dashboard', { api: { me } });
    await screen.findByRole('region', { name: 'Announcements' });
    expect(announcements.current).toHaveBeenCalledWith('c1');
  });
});
