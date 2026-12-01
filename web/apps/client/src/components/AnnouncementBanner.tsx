import { useState } from 'react';
import { useLoad } from '../../../../shared/hooks';
import { Button, Notice } from '../../../../shared/ui';
import { readDismissed, storeDismissed } from '../api/announcements';
import { useAssetApis } from '../api/context';
import { useMe } from '../me';

/**
 * Platform announcements under the top bar, warnings first. Each can be dismissed; this browser remembers it.
 * Announcements are a courtesy, so a failed load shows nothing rather than an error.
 */
export function AnnouncementBanner() {
  const { announcements } = useAssetApis();
  const me = useMe();
  const clientId = me.supportSession ? me.company.id : null;
  const [list] = useLoad(() => announcements.current(clientId), [announcements, clientId]);
  const [dismissed, setDismissed] = useState<string[]>(readDismissed);
  const shown = (list.data ?? [])
    .filter((a) => !dismissed.includes(a.id))
    .sort((a, b) => Number(b.level === 'warn') - Number(a.level === 'warn') || b.startsAt.localeCompare(a.startsAt));
  if (!shown.length) return null;
  const dismiss = (id: string) => {
    const next = [...dismissed, id];
    setDismissed(next);
    storeDismissed(next);
  };
  return (
    <div className="announcements" role="region" aria-label="Announcements">
      {shown.map((a) => (
        <Notice key={a.id} kind={a.level === 'warn' ? 'warn' : 'info'}
          action={<Button size="sm" aria-label={`Dismiss: ${a.title}`} onClick={() => dismiss(a.id)}>Dismiss</Button>}>
          <strong>{a.title}</strong> {a.message}
        </Notice>
      ))}
    </div>
  );
}
