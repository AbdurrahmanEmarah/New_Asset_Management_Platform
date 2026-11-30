import { NotFoundError, RefusedError } from './http';
import { formatQuantity, type InventoryApi, type Part, type PartChange, type PartLine, type StockLevel, type StoreRef } from './inventory';
import { OfflineError } from './types';

const site = 'site-tower-b';
const mainStore: StoreRef = { id: 'st-main', name: 'Main store', siteId: site };
const van: StoreRef = { id: 'st-van', name: 'Van 3', siteId: site };

const part = (id: string, number: string, name: string, unit: string): Part => ({
  id,
  number,
  name,
  unit,
  description: '',
  category: 'Spares',
  active: true,
  onHand: 0,
  reserved: 0,
  available: 0,
});

export const sampleParts: Part[] = [
  part('p-881', 'PRT-0881', 'Fan motor mount kit', 'each'),
  part('p-120', 'PRT-0120', 'V-belt A42', 'each'),
  part('p-310', 'PRT-0310', 'Refrigerant R-134a', 'kg'),
];

/** Sample Inventory API kept in memory, with the rules the server enforces. */
export class MockInventoryApi implements InventoryApi {
  online = true;
  private parts = structuredClone(sampleParts);
  private levels: { partId: string; store: StoreRef; onHand: number; reserved: number; bin: string }[] = [
    { partId: 'p-881', store: mainStore, onHand: 6, reserved: 2, bin: 'A-03' },
    { partId: 'p-881', store: van, onHand: 1, reserved: 0, bin: '' },
    { partId: 'p-120', store: mainStore, onHand: 12, reserved: 0, bin: 'B-11' },
    { partId: 'p-310', store: mainStore, onHand: 8.5, reserved: 0, bin: 'Gas cage' },
  ];
  private lines: PartLine[] = [];
  private counter = 0;
  /** Tests: the reason the server gives for not planning parts on a job. */
  cannotPlanReason: string | null = null;
  private readonly latency: number;

  constructor(options: { latency?: number } = {}) {
    this.latency = options.latency ?? 300;
  }

  private async wait() {
    if (this.latency > 0) await new Promise((r) => setTimeout(r, this.latency));
    if (!this.online) throw new OfflineError();
  }

  private ref(p: Part) {
    return { id: p.id, number: p.number, name: p.name, unit: p.unit };
  }

  private withTotals(p: Part): Part {
    const mine = this.levels.filter((l) => l.partId === p.id);
    const onHand = mine.reduce((s, l) => s + l.onHand, 0);
    const reserved = mine.reduce((s, l) => s + l.reserved, 0);
    return { ...p, onHand, reserved, available: onHand - reserved };
  }

  async searchParts(term: string) {
    await this.wait();
    const t = term.trim().toLowerCase();
    return this.parts.filter((p) => p.number.toLowerCase().includes(t) || p.name.toLowerCase().includes(t)).map((p) => this.withTotals(p));
  }

  async findPartByNumber(number: string) {
    await this.wait();
    const p = this.parts.find((x) => x.number.toUpperCase() === number.trim().toUpperCase());
    return p ? this.withTotals(p) : null;
  }

  async getPart(id: string) {
    await this.wait();
    const p = this.parts.find((x) => x.id === id);
    return p ? this.withTotals(p) : null;
  }

  async stock(partId: string, siteId?: string | null): Promise<StockLevel[]> {
    await this.wait();
    const p = this.parts.find((x) => x.id === partId);
    if (!p) return [];
    return this.levels
      .filter((l) => l.partId === partId && (!siteId || l.store.siteId === siteId))
      .map((l) => ({ part: this.ref(p), store: l.store, onHand: l.onHand, reserved: l.reserved, available: l.onHand - l.reserved, bin: l.bin, low: false }));
  }

  async workOrderParts(workOrderId: string) {
    await this.wait();
    return {
      workOrderId,
      number: workOrderId,
      lines: structuredClone(this.lines.filter((l) => l.workOrderId === workOrderId)),
      cannotPlanReason: this.cannotPlanReason,
    };
  }

  async send(change: PartChange) {
    await this.wait();
    if (change.kind === 'part.plan') {
      if (this.cannotPlanReason) throw new RefusedError(this.cannotPlanReason, 409);
      const level = this.levels.find((l) => l.partId === change.part.id && l.store.id === change.store.id);
      const free = level ? level.onHand - level.reserved : 0;
      if (!level || change.quantity > free) {
        throw new RefusedError(
          `Only ${formatQuantity(free, change.part.unit)} ${change.part.name} are free in ${change.store.name}. Plan less, choose another store, or receive more first.`,
          409,
        );
      }
      level.reserved += change.quantity;
      this.lines.push({
        id: `line-${++this.counter}`,
        workOrderId: change.workOrderId,
        part: change.part,
        store: change.store,
        planned: change.quantity,
        used: null,
        state: 'planned',
        issued: 0,
        addedByName: 'Sam Field',
        addedAt: new Date().toISOString(),
        cannotChangeReason: null,
      });
      return;
    }
    const line = this.lines.find((l) => l.id === change.lineId && l.workOrderId === change.workOrderId);
    if (!line) throw new NotFoundError('This part line was removed in the office.');
    if (line.cannotChangeReason) throw new RefusedError(line.cannotChangeReason, 409);
    const level = this.levels.find((l) => l.partId === line.part.id && l.store.id === line.store.id)!;
    if (change.kind === 'part.use') {
      if (change.usedQuantity > line.planned) {
        throw new RefusedError(`Used can be at most the planned ${formatQuantity(line.planned, line.part.unit)}. Plan more first.`, 400);
      }
      if (change.usedQuantity === 0) {
        level.reserved -= line.planned;
        line.state = 'released';
        line.cannotChangeReason = 'This part was released.';
      }
      line.used = change.usedQuantity;
      return;
    }
    level.reserved -= line.planned;
    this.lines = this.lines.filter((l) => l !== line);
  }

  /** Tests: the office issues a line (e.g. the job was completed elsewhere). */
  officeIssues(lineId: string) {
    const line = this.lines.find((l) => l.id === lineId)!;
    Object.assign(line, { state: 'issued', issued: line.used ?? line.planned, cannotChangeReason: 'This part was issued when the job was completed.' });
  }
}
