import { act, fireEvent, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { ApiError } from '../../../shared/api/http';
import { createDemoAccessApi } from './api/demo';
import { createDemoNotificationsApi } from './api/demoNotifications';
import { POLL_MS } from './components/NotificationBell';
import { renderWorkspace } from './test-utils';
import { firstDayOfWeek, weekBounds } from './week';

const bell = (name: RegExp | string = /^Notifications/) => screen.findByRole('button', { name });
const panel = () => screen.getByRole('group', { name: 'Notifications' });

afterEach(() => vi.useRealTimers());

describe('Notification bell', () => {
  it('shows the unread count and lists the newest, unread ones marked', async () => {
    renderWorkspace('/dashboard');
    const button = await bell('Notifications, 2 unread');
    expect(within(button).getByText('2')).toBeInTheDocument();
    await userEvent.click(button);
    expect(button).toHaveAttribute('aria-expanded', 'true');
    const items = within(panel()).getAllByRole('listitem');
    expect(items).toHaveLength(4);
    expect(within(items[0]!).getByText(/Unread:/)).toBeInTheDocument();
    expect(within(items[0]!).getByText(/WO-000002 was assigned to you/)).toBeInTheDocument();
    expect(within(items[3]!).queryByText(/Unread:/)).not.toBeInTheDocument();
  });

  it('marks one read and opens its link', async () => {
    const { notifications } = renderWorkspace('/dashboard');
    await userEvent.click(await bell('Notifications, 2 unread'));
    await userEvent.click(within(panel()).getByRole('button', { name: /WO-000002 was assigned to you/ }));
    expect(notifications.markRead).toHaveBeenCalledWith('n1');
    expect(await screen.findByRole('heading', { name: /Condenser fan 2 vibration high/ })).toBeInTheDocument();
    expect(await bell('Notifications, 1 unread')).toBeInTheDocument();
  });

  it('marks all read, and says why the button is off when nothing is unread', async () => {
    const { notifications } = renderWorkspace('/dashboard');
    await userEvent.click(await bell('Notifications, 2 unread'));
    await userEvent.click(within(panel()).getByRole('button', { name: 'Mark all read' }));
    expect(notifications.markAllRead).toHaveBeenCalled();
    expect(await bell('Notifications')).toBeInTheDocument();
    await waitFor(() => expect(within(panel()).queryByText(/Unread:/)).not.toBeInTheDocument());
    expect(within(panel()).getByRole('button', { name: /Mark all read/ })).toHaveAttribute('aria-disabled', 'true');
    expect(within(panel()).getByText('Nothing is unread.')).toBeInTheDocument();
  });

  it('shows an empty state, and closes on Escape back to the bell', async () => {
    renderWorkspace('/dashboard', { assets: { noNotifications: true } });
    const button = await bell('Notifications');
    button.focus();
    await userEvent.keyboard('{Enter}');
    expect(await within(panel()).findByText("You're all caught up.")).toBeInTheDocument();
    await userEvent.keyboard('{Escape}');
    expect(screen.queryByRole('group', { name: 'Notifications' })).not.toBeInTheDocument();
    expect(button).toHaveFocus();
  });

  it('shows a load error with Try again', async () => {
    const demo = createDemoNotificationsApi();
    let down = true;
    const list = vi.fn(async (pageSize?: number) => {
      if (down) throw new ApiError(503, 'The service is down.');
      return demo.list(pageSize);
    });
    renderWorkspace('/dashboard', { assets: { notifications: { list } } });
    await userEvent.click(await bell('Notifications'));
    expect(await within(panel()).findByText(/Notifications didn't load: The service is down./)).toBeInTheDocument();
    down = false;
    await userEvent.click(within(panel()).getByRole('button', { name: 'Try again' }));
    expect(await bell('Notifications, 2 unread')).toBeInTheDocument();
  });

  it('refreshes every minute while visible, and on focus', async () => {
    vi.useFakeTimers({ shouldAdvanceTime: true });
    const { notifications } = renderWorkspace('/dashboard');
    await bell('Notifications, 2 unread');
    const calls = () => vi.mocked(notifications.list).mock.calls.length;
    const before = calls();
    await act(async () => { vi.advanceTimersByTime(POLL_MS); });
    await waitFor(() => expect(calls()).toBe(before + 1));
    Object.defineProperty(document, 'visibilityState', { configurable: true, get: () => 'hidden' });
    await act(async () => { vi.advanceTimersByTime(POLL_MS); });
    expect(calls()).toBe(before + 1);
    Object.defineProperty(document, 'visibilityState', { configurable: true, get: () => 'visible' });
    fireEvent(window, new Event('focus'));
    await waitFor(() => expect(calls()).toBe(before + 2));
  });

  it('hides the badge and asks for nothing under a support pass', async () => {
    const base = createDemoAccessApi();
    const me = vi.fn(async () => ({ ...(await base.me()), supportSession: { passId: 'p1', access: 'read' as const, expiresAt: '2026-11-24T12:30:00Z' } }));
    const { notifications } = renderWorkspace('/dashboard', { api: { me } });
    await userEvent.click(await bell('Notifications'));
    expect(within(panel()).getByText(/none show during a support session/)).toBeInTheDocument();
    expect(notifications.list).not.toHaveBeenCalled();
  });
});

describe('Week bounds for "Due this week"', () => {
  it('starts on the locale\'s first day, or Monday', () => {
    expect(firstDayOfWeek('en-GB')).toBe(1);
    expect(firstDayOfWeek('en-US')).toBe(7);
    expect(firstDayOfWeek('not a locale!')).toBe(1);
    const sunday = new Date(2026, 10, 29);
    expect(weekBounds(sunday, 1)).toEqual({ start: '2026-11-23', end: '2026-11-30' });
    expect(weekBounds(sunday, 7)).toEqual({ start: '2026-11-29', end: '2026-12-06' });
    expect(weekBounds(new Date(2026, 11, 30), 1)).toEqual({ start: '2026-12-28', end: '2027-01-04' });
  });

  it('asks the list for open work due in that week', async () => {
    vi.useFakeTimers({ shouldAdvanceTime: true, now: new Date('2026-11-29T12:00:00Z') });
    const { workorders } = renderWorkspace('/dashboard');
    await screen.findByRole('link', { name: /^Due this week: \d/ });
    const { start, end } = weekBounds(new Date(), firstDayOfWeek(navigator.language));
    expect(workorders.list).toHaveBeenCalledWith(expect.objectContaining({ status: 'requested', dueAfter: start, dueBefore: end, pageSize: 1 }));
    expect(vi.mocked(workorders.list).mock.calls.every(([q]) => q.pageSize === 1)).toBe(true);
  });
});
