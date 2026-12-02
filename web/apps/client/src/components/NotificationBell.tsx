import { useEffect, useId, useRef, useState } from 'react';
import { useNavigate } from 'react-router';
import { useLoad } from '../../../../shared/hooks';
import { Button, Notice } from '../../../../shared/ui';
import { useAssetApis } from '../api/context';
import type { AppNotification } from '../api/notifications';
import { useMe } from '../me';

export const POLL_MS = 60_000;
const PAGE_SIZE = 20;
const when = new Intl.DateTimeFormat('en-GB', { day: 'numeric', month: 'short', hour: '2-digit', minute: '2-digit' });

/**
 * The bell in the top bar: unread count, and a panel with the newest notifications.
 * Refreshes every minute while the tab is visible, and when the window gets focus.
 * Under a support pass there are none for the visitor, so it doesn't ask and shows no badge.
 */
export function NotificationBell() {
  const me = useMe();
  const { notifications } = useAssetApis();
  const navigate = useNavigate();
  const support = Boolean(me.supportSession);
  const [open, setOpen] = useState(false);
  const [busy, setBusy] = useState(false);
  const [actionError, setActionError] = useState<string | null>(null);
  const panelId = useId();
  const ref = useRef<HTMLDivElement>(null);
  const buttonRef = useRef<HTMLButtonElement>(null);

  const [page, reload] = useLoad(
    () => (support ? Promise.resolve({ items: [], total: 0, unread: 0, page: 1, pageSize: PAGE_SIZE }) : notifications.list(PAGE_SIZE)),
    [notifications, support],
  );

  useEffect(() => {
    if (support) return;
    const tick = () => {
      if (document.visibilityState === 'visible') reload();
    };
    const id = window.setInterval(tick, POLL_MS);
    document.addEventListener('visibilitychange', tick);
    window.addEventListener('focus', tick);
    return () => {
      window.clearInterval(id);
      document.removeEventListener('visibilitychange', tick);
      window.removeEventListener('focus', tick);
    };
  }, [reload, support]);

  useEffect(() => {
    if (!open) return;
    const onDown = (e: MouseEvent) => {
      if (!ref.current?.contains(e.target as Node)) setOpen(false);
    };
    const onKey = (e: KeyboardEvent) => {
      if (e.key === 'Escape') {
        setOpen(false);
        buttonRef.current?.focus();
      }
    };
    document.addEventListener('mousedown', onDown);
    document.addEventListener('keydown', onKey);
    return () => {
      document.removeEventListener('mousedown', onDown);
      document.removeEventListener('keydown', onKey);
    };
  }, [open]);

  const unread = support ? 0 : (page.data?.unread ?? 0);
  const items = page.data?.items ?? [];

  const toggle = () => {
    if (!open) {
      setActionError(null);
      reload();
    }
    setOpen((o) => !o);
  };

  const openItem = async (n: AppNotification) => {
    setActionError(null);
    if (!n.read) {
      try {
        await notifications.markRead(n.id);
      } catch {
        // Still take them there; it shows as unread until the next refresh.
      }
    }
    setOpen(false);
    reload();
    navigate(n.link);
  };

  const markAll = async () => {
    setBusy(true);
    setActionError(null);
    try {
      await notifications.markAllRead();
      reload();
    } catch (err) {
      setActionError(`Couldn't mark them read: ${err instanceof Error ? err.message : 'try again.'}`);
    } finally {
      setBusy(false);
    }
  };

  const label = unread ? `Notifications, ${unread} unread` : 'Notifications';

  return (
    <div className="usermenu" ref={ref}>
      <button ref={buttonRef} type="button" className="bell-button" aria-expanded={open} aria-controls={panelId} aria-label={label} onClick={toggle}>
        <svg width="20" height="20" viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth="2" strokeLinecap="round" strokeLinejoin="round" aria-hidden="true">
          <path d="M6 8a6 6 0 1 1 12 0c0 7 3 9 3 9H3s3-2 3-9" />
          <path d="M10.3 21a1.94 1.94 0 0 0 3.4 0" />
        </svg>
        {unread ? <span className="bell-badge mono" aria-hidden="true">{unread > 9 ? '9+' : unread}</span> : null}
      </button>
      {open ? (
        <div id={panelId} className="usermenu-panel bell-panel card" role="group" aria-label="Notifications">
          <div className="bell-head">
            <strong>Notifications</strong>
            {support ? null : (
              <Button size="sm" onClick={() => void markAll()} busy={busy} disabledReason={page.data && !unread ? 'Nothing is unread.' : page.data ? undefined : 'Notifications are still loading.'}>
                Mark all read
              </Button>
            )}
          </div>
          {actionError ? <span className="field-error">{actionError}</span> : null}
          {support ? (
            <p className="muted bell-empty">Notifications go to the company's own people, so none show during a support session.</p>
          ) : page.status === 'error' ? (
            <Notice kind="error" action={<Button size="sm" onClick={reload}>Try again</Button>}>Notifications didn't load: {page.error.message}</Notice>
          ) : !page.data ? (
            <p className="muted bell-empty" role="status">Loading notifications…</p>
          ) : items.length === 0 ? (
            <p className="muted bell-empty">You're all caught up.</p>
          ) : (
            <ul className="bell-list">
              {items.map((n) => (
                <li key={n.id}>
                  <button type="button" className={`bell-item${n.read ? '' : ' bell-unread'}`} onClick={() => void openItem(n)}>
                    <span className="bell-dot" aria-hidden="true" />
                    <span className="bell-text">
                      {n.kind === 'low_stock' ? <span className="bell-kind">Low stock</span> : null}
                      <span className="bell-title">{n.read ? null : <span className="visually-hidden">Unread: </span>}{n.title}</span>
                      <span className="bell-body muted">{n.body}</span>
                      <span className="bell-at muted mono">{when.format(new Date(n.at))}</span>
                    </span>
                  </button>
                </li>
              ))}
            </ul>
          )}
        </div>
      ) : null}
    </div>
  );
}
