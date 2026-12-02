import type { Change } from '@/api/types';
import { formatQuantity, type PartChange, type PartLine } from '@/api/inventory';

/** A line as the phone shows it: the server's line, or one planned on the phone and not sent yet. */
export type ShownLine = PartLine & { local: boolean };

/** The work order's part lines with the part changes still waiting on the phone applied. */
export function applyPartChanges(workOrderId: string, lines: PartLine[], changes: readonly Change[], me = 'You'): ShownLine[] {
  let shown: ShownLine[] = lines.map((l) => ({ ...l, local: false }));
  for (const c of changes) {
    if (!c.kind.startsWith('part.')) continue;
    const p = c as PartChange;
    if (p.workOrderId !== workOrderId) continue;
    switch (p.kind) {
      case 'part.plan':
        shown = [
          ...shown,
          {
            id: p.localId,
            workOrderId,
            part: p.part,
            store: p.store,
            planned: p.quantity,
            used: null,
            state: 'planned',
            issued: 0,
            addedByName: me,
            addedAt: new Date().toISOString(),
            cannotChangeReason: null,
            local: true,
          },
        ];
        break;
      case 'part.use':
        shown = shown.map((l) => (l.id === p.lineId ? { ...l, used: p.usedQuantity, state: p.usedQuantity === 0 ? 'released' : l.state } : l));
        break;
      case 'part.remove':
        shown = shown.filter((l) => l.id !== p.lineId);
        break;
    }
  }
  return shown;
}

/** Why this line can't be changed now, or null. */
export function lineChangeReason(line: ShownLine): string | null {
  if (line.local) return 'This part is saved on this phone. You can change it once it has been sent to the office.';
  if (line.cannotChangeReason) return line.cannotChangeReason;
  if (line.state === 'released') return 'This part was released.';
  if (line.state === 'issued') return 'This part was issued from the store.';
  return null;
}

export function describePartChange(c: PartChange): string {
  switch (c.kind) {
    case 'part.plan':
      return `${c.number}: plan ${formatQuantity(c.quantity, c.part.unit)} ${c.part.number}`;
    case 'part.use':
      return `${c.number}: ${c.partNumber} used ${c.usedQuantity}`;
    case 'part.remove':
      return `${c.number}: remove ${c.partNumber}`;
  }
}
