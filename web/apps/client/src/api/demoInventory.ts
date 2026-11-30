/** In-memory Inventory shaped like the contract, for tests and the demo. */
import { ApiError } from '../../../../shared/api/http';
import {
  formatQty, isWholeUnit,
  type InventoryApi, type Movement, type MovementKind, type Part, type PartInput, type PartLine, type PurchaseAction, type PurchaseInput,
  type PurchaseRequest, type StockLevel, type Store, type StoreInput, type StoreRef, type WorkOrderParts,
} from './inventory';

const clone = <T,>(v: T): T => structuredClone(v);
const invalid = (errors: Record<string, string[]>) => new ApiError(400, 'Fix the highlighted fields and try again.', errors);
const SITE_NAMES: Record<string, string> = { hq: 'HQ Tower', 'tower-b': 'Tower B', north: 'North depot', wh1: 'Warehouse 1', yard: 'Plant yard' };
const ME = 'Mona Haddad';

type StoredPart = Omit<Part, 'onHand' | 'reserved' | 'available' | 'cannotArchiveReason'>;
interface Level { storeId: string; partId: string; onHand: number; reserved: number; minLevel: number; reorderQuantity: number; bin: string; updatedAt: string }
type StoredStore = Omit<Store, 'parts' | 'lowParts' | 'siteName'>;
type StoredPurchase = Omit<PurchaseRequest, 'actions' | 'cannotEditReason' | 'total' | 'store'> & { storeId: string };
type StoredLine = Omit<PartLine, 'cannotChangeReason' | 'store' | 'part'> & { storeId: string; partId: string };

const AT = '2026-11-25T09:00:00Z';
const PART_SEEDS: StoredPart[] = [
  { id: 'p1', number: 'FLT-2020', name: 'Air filter 20×20', description: 'Pleated MERV 8 panel filter.', unit: 'each', category: 'Filters', compatibleTypeIds: ['t-hvac'], unitCost: 12.5, active: true, updatedAt: AT, version: 1 },
  { id: 'p2', number: 'BLT-A42', name: 'V-belt A42', description: '', unit: 'each', category: 'Belts', compatibleTypeIds: ['t-hvac'], unitCost: 18, active: true, updatedAt: AT, version: 1 },
  { id: 'p3', number: 'REF-R410A', name: 'Refrigerant R410A', description: 'Sold by the kilogram from 11.3 kg cylinders.', unit: 'kg', category: 'Refrigerants', compatibleTypeIds: ['t-hvac'], unitCost: 34.75, active: true, updatedAt: AT, version: 1 },
  { id: 'p4', number: 'OIL-15W40', name: 'Engine oil 15W-40', description: '', unit: 'litre', category: 'Fluids', compatibleTypeIds: ['t-veh'], unitCost: 6.2, active: true, updatedAt: AT, version: 1 },
  { id: 'p5', number: 'CAP-35', name: 'Run capacitor 35 µF', description: '', unit: 'each', category: 'Electrical', compatibleTypeIds: ['t-hvac'], unitCost: 21, active: true, updatedAt: AT, version: 1 },
  { id: 'p6', number: 'THM-100', name: 'Thermostat (old model)', description: 'Replaced by THM-200.', unit: 'each', category: 'Electrical', compatibleTypeIds: [], unitCost: 45, active: false, updatedAt: AT, version: 2 },
];
const STORE_SEEDS: StoredStore[] = [
  { id: 'st-hq', siteId: 'hq', name: 'HQ main store', active: true },
  { id: 'st-tb', siteId: 'tower-b', name: 'Tower B plant room cage', active: true },
  { id: 'st-north', siteId: 'north', name: 'North depot stores', active: true },
];
const lvl = (storeId: string, partId: string, onHand: number, minLevel: number, reorderQuantity: number, bin: string, reserved = 0): Level =>
  ({ storeId, partId, onHand, reserved, minLevel, reorderQuantity, bin, updatedAt: AT });
const LEVEL_SEEDS: Level[] = [
  lvl('st-hq', 'p1', 24, 10, 20, 'A-01'),
  lvl('st-hq', 'p2', 3, 4, 6, 'A-04'),
  lvl('st-tb', 'p1', 6, 4, 10, 'C-1'),
  lvl('st-tb', 'p3', 8.5, 5, 11.3, 'Gas rack', 2),
  lvl('st-tb', 'p5', 2, 3, 5, 'C-3', 1),
  lvl('st-north', 'p4', 60, 40, 100, 'Drum 2'),
];
const mv = (id: string, at: string, kind: MovementKind, storeId: string, partId: string, quantity: number, onHandAfter: number, reason: string, extra: Partial<Movement> = {}) =>
  ({ id, at, kind, storeId, partId, quantity, onHandAfter, reason, unitCost: null, workOrderId: null, workOrderNumber: null, purchaseRequestId: null, transferId: null, byName: 'Sara Nasser', ...extra });
const MOVEMENT_SEEDS = [
  mv('m1', '2026-11-20T08:00:00Z', 'receive', 'st-hq', 'p1', 30, 30, 'Delivery note 4471', { unitCost: 12.5 }),
  mv('m2', '2026-11-22T10:00:00Z', 'issue', 'st-hq', 'p1', -6, 24, 'Filter change, AHU-04', { workOrderId: 'wo1', workOrderNumber: 'WO-000001' }),
  mv('m3', '2026-11-24T09:30:00Z', 'adjust', 'st-hq', 'p2', -1, 3, 'Stock count: one belt damaged'),
  mv('m4', '2026-11-26T14:00:00Z', 'receive', 'st-tb', 'p3', 11.3, 11.3, 'Cylinder delivered', { unitCost: 34.75 }),
  mv('m5', '2026-11-27T11:00:00Z', 'issue', 'st-tb', 'p3', -2.8, 8.5, 'Chiller top-up', { workOrderId: 'wo3', workOrderNumber: 'WO-000003', byName: 'Yusuf Rahman' }),
];
const PURCHASE_SEEDS: StoredPurchase[] = [
  { id: 'pr1', number: 'PR-000001', storeId: 'st-hq', status: 'draft', lines: [{ part: { id: 'p2', number: 'BLT-A42', name: 'V-belt A42', unit: 'each' }, quantity: 6, unitCost: 18, total: 108 }],
    note: 'Belts are below the minimum.', requestedByName: ME, decidedByName: null, rejectReason: null, createdAt: '2026-11-28T09:00:00Z', updatedAt: '2026-11-28T09:00:00Z', submittedAt: null, decidedAt: null, receivedAt: null },
  { id: 'pr2', number: 'PR-000002', storeId: 'st-tb', status: 'submitted', lines: [{ part: { id: 'p5', number: 'CAP-35', name: 'Run capacitor 35 µF', unit: 'each' }, quantity: 5, unitCost: 21, total: 105 }],
    note: '', requestedByName: 'Sara Nasser', decidedByName: null, rejectReason: null, createdAt: '2026-11-27T09:00:00Z', updatedAt: '2026-11-27T12:00:00Z', submittedAt: '2026-11-27T12:00:00Z', decidedAt: null, receivedAt: null },
  { id: 'pr3', number: 'PR-000003', storeId: 'st-north', status: 'approved', lines: [{ part: { id: 'p4', number: 'OIL-15W40', name: 'Engine oil 15W-40', unit: 'litre' }, quantity: 100, unitCost: 6.2, total: 620 }],
    note: 'Quarterly oil order.', requestedByName: 'Sara Nasser', decidedByName: ME, rejectReason: null, createdAt: '2026-11-20T09:00:00Z', updatedAt: '2026-11-21T09:00:00Z', submittedAt: '2026-11-20T10:00:00Z', decidedAt: '2026-11-21T09:00:00Z', receivedAt: null },
];
const LINE_SEEDS: StoredLine[] = [
  { id: 'pl1', workOrderId: 'wo3', partId: 'p3', storeId: 'st-tb', planned: 2, used: null, state: 'planned', issued: 0, addedByName: 'Yusuf Rahman', addedAt: '2026-11-27T10:00:00Z' },
  { id: 'pl2', workOrderId: 'wo3', partId: 'p3', storeId: 'st-tb', planned: 3, used: 2.8, state: 'issued', issued: 2.8, addedByName: 'Yusuf Rahman', addedAt: '2026-11-26T10:00:00Z' },
  { id: 'pl3', workOrderId: 'wo2', partId: 'p5', storeId: 'st-tb', planned: 1, used: null, state: 'planned', issued: 0, addedByName: ME, addedAt: '2026-11-28T10:00:00Z' },
];

/** Work order number and open/finished state, from the work orders fake. */
export function workOrderInfo(workorders: { get(id: string): Promise<{ number: string; status: string }> }) {
  return async (id: string) => {
    const w = await workorders.get(id);
    return { number: w.number, open: !['completed', 'closed', 'cancelled'].includes(w.status) };
  };
}

export interface DemoInventoryOptions {
  now?: () => Date;
  /** Looks up a work order's number and whether it's still open, for parts on work orders. */
  workOrder?: (id: string) => Promise<{ number: string; open: boolean }>;
}

export function createDemoInventoryApi(options: DemoInventoryOptions = {}): InventoryApi {
  const now = options.now ?? (() => new Date());
  const workOrder = options.workOrder ?? (async (id: string) => ({ number: `WO-${id.replace(/\D/g, '').padStart(6, '0')}`, open: true }));
  let parts: StoredPart[] = clone(PART_SEEDS);
  const stores: StoredStore[] = clone(STORE_SEEDS);
  const levels: Level[] = clone(LEVEL_SEEDS);
  const movements = clone(MOVEMENT_SEEDS);
  const purchases: StoredPurchase[] = clone(PURCHASE_SEEDS);
  const lines: StoredLine[] = clone(LINE_SEEDS);
  let seq = 100;
  const nextId = (p: string) => `${p}${++seq}`;

  const part = (id: string) => {
    const p = parts.find((x) => x.id === id);
    if (!p) throw new ApiError(404, 'No part has this id.');
    return p;
  };
  const store = (id: string) => {
    const s = stores.find((x) => x.id === id);
    if (!s) throw new ApiError(404, 'No store has this id.');
    return s;
  };
  const partRef = (p: StoredPart) => ({ id: p.id, number: p.number, name: p.name, unit: p.unit });
  const storeRef = (s: StoredStore): StoreRef => ({ id: s.id, name: s.name, siteId: s.siteId });
  const level = (storeId: string, partId: string, create = false) => {
    let l = levels.find((x) => x.storeId === storeId && x.partId === partId);
    if (!l && create) levels.push((l = lvl(storeId, partId, 0, 0, 0, '')));
    return l;
  };
  const isLow = (l: Level) => l.minLevel > 0 && l.onHand - l.reserved <= l.minLevel;
  const levelOut = (l: Level): StockLevel => ({
    part: partRef(part(l.partId)), store: storeRef(store(l.storeId)), onHand: l.onHand, reserved: l.reserved, available: round(l.onHand - l.reserved),
    minLevel: l.minLevel, reorderQuantity: l.reorderQuantity, bin: l.bin, low: isLow(l), updatedAt: l.updatedAt,
  });
  const partOut = (p: StoredPart): Part => {
    const mine = levels.filter((l) => l.partId === p.id);
    const onHand = round(mine.reduce((n, l) => n + l.onHand, 0));
    const reserved = round(mine.reduce((n, l) => n + l.reserved, 0));
    return {
      ...clone(p), onHand, reserved, available: round(onHand - reserved),
      cannotArchiveReason: p.active && onHand > 0 ? `${p.number} still has ${formatQty(onHand, p.unit)} in stock. Issue, transfer or adjust it to 0 first.` : null,
    };
  };
  const storeOut = (s: StoredStore): Store => {
    const mine = levels.filter((l) => l.storeId === s.id);
    return { ...clone(s), siteName: SITE_NAMES[s.siteId] ?? s.siteId, parts: mine.length, lowParts: mine.filter(isLow).length };
  };
  const movementOut = (m: (typeof movements)[number]): Movement => {
    const { storeId, partId, ...rest } = m;
    return { ...clone(rest), part: partRef(part(partId)), store: storeRef(store(storeId)) };
  };

  const checkQty = (field: string, q: unknown, unit: string, allowZero = false) => {
    if (typeof q !== 'number' || Number.isNaN(q) || q < 0 || (!allowZero && q === 0)) throw invalid({ [field]: [allowZero ? 'Enter a quantity of 0 or more.' : 'Enter a quantity above 0.'] });
    if (isWholeUnit(unit) && !Number.isInteger(q)) throw invalid({ [field]: ['This part is counted in whole units (each). Enter a whole number.'] });
  };
  const record = (kind: MovementKind, l: Level, quantity: number, reason: string, extra: Partial<Movement> = {}) => {
    l.onHand = round(l.onHand + quantity);
    l.updatedAt = now().toISOString();
    const m = mv(nextId('m'), now().toISOString(), kind, l.storeId, l.partId, quantity, l.onHand, reason, { byName: ME, ...extra });
    movements.push(m);
    return m;
  };
  const change = (ls: Level[], ms: (typeof movements)[number][]) => ({ levels: ls.map(levelOut), movements: ms.map(movementOut) });
  const take = (l: Level, quantity: number) => {
    const p = part(l.partId);
    const available = round(l.onHand - l.reserved);
    if (quantity > available) {
      const s = store(l.storeId);
      throw new ApiError(409, `Only ${formatQty(available, p.unit)} of ${p.number} are free in ${s.name}${l.reserved ? `; ${formatQty(l.reserved, p.unit)} are reserved for work orders` : ''}.`);
    }
  };

  const purchaseOut = (r: StoredPurchase): PurchaseRequest => {
    const { storeId, ...rest } = r;
    const reasons: Record<PurchaseAction, string | null> = {
      submit: r.status !== 'draft' ? 'Only a draft can be submitted.' : r.lines.length === 0 ? 'Add at least one line first.' : null,
      approve: r.status !== 'submitted' ? 'Only a submitted request can be approved.' : null,
      reject: r.status !== 'submitted' ? 'Only a submitted request can be rejected.' : null,
      receive: r.status !== 'approved' ? 'Only an approved request can be received.' : null,
    };
    return {
      ...clone(rest), store: storeRef(store(storeId)), total: round(r.lines.reduce((n, x) => n + x.total, 0)),
      cannotEditReason: r.status === 'draft' ? null : `${r.number} is ${r.status}; only drafts can be changed.`,
      actions: (Object.keys(reasons) as PurchaseAction[]).map((action) => ({ action, cannotReason: reasons[action] })),
    };
  };
  const findPurchase = (id: string) => {
    const r = purchases.find((x) => x.id === id);
    if (!r) throw new ApiError(404, 'No purchase request has this id.');
    return r;
  };
  const purchaseLines = (body: PurchaseInput) => {
    store(body.storeId);
    if (!body.lines.length) throw invalid({ lines: ['Add at least one part.'] });
    return body.lines.map((x) => {
      const p = part(x.partId);
      checkQty('lines', x.quantity, p.unit);
      return { part: partRef(p), quantity: x.quantity, unitCost: x.unitCost, total: round(x.quantity * x.unitCost) };
    });
  };
  const decide = (r: StoredPurchase, action: PurchaseAction) => {
    const reason = purchaseOut(r).actions.find((a) => a.action === action)?.cannotReason;
    if (reason) throw new ApiError(409, reason);
  };

  const woParts = async (workOrderId: string): Promise<WorkOrderParts> => {
    const w = await workOrder(workOrderId);
    return {
      workOrderId, number: w.number, cannotPlanReason: w.open ? null : `${w.number} is finished, so parts can't be planned on it.`,
      lines: lines.filter((l) => l.workOrderId === workOrderId).map(({ storeId, partId, ...l }) => ({
        ...clone(l), part: partRef(part(partId)), store: storeRef(store(storeId)),
        cannotChangeReason: !w.open ? `${w.number} is finished.` : l.state === 'issued' ? 'These parts were issued. Return any unused ones from Movements.' : l.state === 'released' ? 'This line was released.' : null,
      })),
    };
  };
  const line = (workOrderId: string, lineId: string) => {
    const l = lines.find((x) => x.id === lineId && x.workOrderId === workOrderId);
    if (!l) throw new ApiError(404, 'No part line has this id.');
    return l;
  };
  const changeable = async (workOrderId: string, l: StoredLine) => {
    const reason = (await woParts(workOrderId)).lines.find((x) => x.id === l.id)?.cannotChangeReason;
    if (reason) throw new ApiError(409, reason);
  };
  const validatePart = (body: PartInput, id: string | null) => {
    const errors: Record<string, string[]> = {};
    if (!body.number.trim()) errors.number = ['Give the part a number, e.g. FLT-2020.'];
    else if (parts.some((p) => p.id !== id && p.number.toLowerCase() === body.number.trim().toLowerCase())) errors.number = [`${body.number.trim()} is already used by another part.`];
    if (!body.name.trim()) errors.name = ['Give the part a name.'];
    if (!body.unit.trim()) errors.unit = ['Choose a unit, e.g. each, kg or litre.'];
    if (!(body.unitCost >= 0)) errors.unitCost = ['Enter a cost of 0 or more.'];
    if (Object.keys(errors).length) throw invalid(errors);
  };

  return {
    parts: async (q) => {
      const s = q.search.trim().toLowerCase();
      const rows = parts
        .filter((p) => q.active === null || p.active === q.active)
        .filter((p) => !q.category || p.category === q.category)
        .filter((p) => !q.assetTypeId || p.compatibleTypeIds.includes(q.assetTypeId))
        .filter((p) => !s || `${p.number} ${p.name}`.toLowerCase().includes(s))
        .sort((a, b) => a.number.localeCompare(b.number));
      return { items: rows.slice((q.page - 1) * q.pageSize, q.page * q.pageSize).map(partOut), total: rows.length, page: q.page, pageSize: q.pageSize };
    },
    part: async (id) => partOut(part(id)),
    createPart: async (body) => {
      validatePart(body, null);
      const p: StoredPart = { ...clone(body), number: body.number.trim(), name: body.name.trim(), id: nextId('p'), active: true, updatedAt: now().toISOString(), version: 1 };
      parts.push(p);
      return partOut(p);
    },
    updatePart: async (id, body) => {
      const p = part(id);
      validatePart(body, id);
      Object.assign(p, clone(body), { number: body.number.trim(), name: body.name.trim(), updatedAt: now().toISOString(), version: p.version + 1 });
      return partOut(p);
    },
    archivePart: async (id) => {
      const out = partOut(part(id));
      if (out.cannotArchiveReason) throw new ApiError(409, out.cannotArchiveReason);
      parts = parts.map((p) => (p.id === id ? { ...p, active: false } : p));
      return partOut(part(id));
    },
    restorePart: async (id) => {
      part(id).active = true;
      return partOut(part(id));
    },
    stores: async (siteId) => stores.filter((s) => !siteId || s.siteId === siteId).map(storeOut),
    createStore: async (body: StoreInput) => {
      if (!body.name.trim()) throw invalid({ name: ['Give the store a name, e.g. "Main store".'] });
      if (stores.some((s) => s.siteId === body.siteId && s.name.toLowerCase() === body.name.trim().toLowerCase())) throw invalid({ name: ['This site already has a store with that name.'] });
      const s = { id: nextId('st-'), siteId: body.siteId, name: body.name.trim(), active: body.active };
      stores.push(s);
      return storeOut(s);
    },
    updateStore: async (id, body) => {
      const s = store(id);
      if (!body.name.trim()) throw invalid({ name: ['Give the store a name, e.g. "Main store".'] });
      if (!body.active && s.active && levels.some((l) => l.storeId === id && l.onHand > 0)) throw new ApiError(409, `${s.name} still holds stock. Transfer or adjust it to 0 before you stop using the store.`);
      Object.assign(s, { name: body.name.trim(), active: body.active });
      return storeOut(s);
    },
    stock: async (q) => levels
      .filter((l) => (!q.storeId || l.storeId === q.storeId) && (!q.partId || l.partId === q.partId) && (!q.siteId || store(l.storeId).siteId === q.siteId) && (!q.low || isLow(l)))
      .map(levelOut)
      .sort((a, b) => a.store.name.localeCompare(b.store.name) || a.part.number.localeCompare(b.part.number)),
    configureStock: async (storeId, partId, body) => {
      const p = part(partId);
      const errors: Record<string, string[]> = {};
      if (!(body.minLevel >= 0)) errors.minLevel = ['Enter a minimum of 0 or more.'];
      if (!(body.reorderQuantity >= 0)) errors.reorderQuantity = ['Enter a reorder quantity of 0 or more.'];
      if (isWholeUnit(p.unit) && (!Number.isInteger(body.minLevel) || !Number.isInteger(body.reorderQuantity))) errors.minLevel = ['This part is counted in whole units (each). Enter whole numbers.'];
      if (Object.keys(errors).length) throw invalid(errors);
      const l = level(store(storeId).id, partId, true)!;
      Object.assign(l, { minLevel: body.minLevel, reorderQuantity: body.reorderQuantity, bin: body.bin.trim(), updatedAt: now().toISOString() });
      return levelOut(l);
    },
    movements: async (q) => {
      const rows = movements
        .filter((m) => (!q.storeId || m.storeId === q.storeId) && (!q.partId || m.partId === q.partId) && (!q.workOrderId || m.workOrderId === q.workOrderId) && (!q.kind || m.kind === q.kind))
        .sort((a, b) => b.at.localeCompare(a.at) || b.id.localeCompare(a.id));
      return { items: rows.slice((q.page - 1) * q.pageSize, q.page * q.pageSize).map(movementOut), total: rows.length, page: q.page, pageSize: q.pageSize };
    },
    receive: async (body) => {
      const p = part(body.partId);
      checkQty('quantity', body.quantity, p.unit);
      if (!p.active) throw new ApiError(409, `${p.number} is archived. Restore it before you receive more.`);
      const l = level(store(body.storeId).id, p.id, true)!;
      return change([l], [record('receive', l, body.quantity, body.note ?? '', { unitCost: body.unitCost })]);
    },
    issue: async (body) => {
      const p = part(body.partId);
      checkQty('quantity', body.quantity, p.unit);
      const l = level(store(body.storeId).id, p.id, true)!;
      take(l, body.quantity);
      const wo = body.workOrderId ? await workOrder(body.workOrderId) : null;
      return change([l], [record('issue', l, -body.quantity, body.note ?? '', { workOrderId: body.workOrderId, workOrderNumber: wo?.number ?? null })]);
    },
    returnParts: async (body) => {
      const p = part(body.partId);
      checkQty('quantity', body.quantity, p.unit);
      const l = level(store(body.storeId).id, p.id, true)!;
      const wo = body.workOrderId ? await workOrder(body.workOrderId) : null;
      return change([l], [record('return', l, body.quantity, body.note ?? '', { workOrderId: body.workOrderId, workOrderNumber: wo?.number ?? null })]);
    },
    adjust: async (body) => {
      const p = part(body.partId);
      if (!body.reason.trim()) throw invalid({ reason: ['Say why, e.g. "Stock count" or "Damaged".'] });
      const l = level(store(body.storeId).id, p.id, true)!;
      let delta: number;
      if (body.countedQuantity !== null) {
        checkQty('countedQuantity', body.countedQuantity, p.unit, true);
        delta = round(body.countedQuantity - l.onHand);
      } else {
        if (typeof body.change !== 'number' || body.change === 0) throw invalid({ change: ['Enter a change other than 0.'] });
        if (isWholeUnit(p.unit) && !Number.isInteger(body.change)) throw invalid({ change: ['This part is counted in whole units (each). Enter a whole number.'] });
        delta = body.change;
      }
      if (delta === 0) throw new ApiError(409, `${store(l.storeId).name} already holds ${formatQty(l.onHand, p.unit)} of ${p.number}; nothing to adjust.`);
      if (l.onHand + delta < l.reserved) throw new ApiError(409, `That would leave ${formatQty(round(l.onHand + delta), p.unit)}, but ${formatQty(l.reserved, p.unit)} are reserved for work orders. Release those first.`);
      return change([l], [record('adjust', l, delta, body.reason.trim())]);
    },
    transfer: async (body) => {
      const p = part(body.partId);
      checkQty('quantity', body.quantity, p.unit);
      if (body.fromStoreId === body.toStoreId) throw invalid({ toStoreId: ['Choose a different store to move the parts to.'] });
      const from = level(store(body.fromStoreId).id, p.id, true)!;
      const to = level(store(body.toStoreId).id, p.id, true)!;
      take(from, body.quantity);
      const transferId = nextId('t');
      const out = record('transfer_out', from, -body.quantity, body.note ?? '', { transferId });
      const into = record('transfer_in', to, body.quantity, body.note ?? '', { transferId });
      return change([from, to], [out, into]);
    },
    workOrderParts: woParts,
    planPart: async (workOrderId, body) => {
      const current = await woParts(workOrderId);
      if (current.cannotPlanReason) throw new ApiError(409, current.cannotPlanReason);
      const p = part(body.partId);
      checkQty('quantity', body.quantity, p.unit);
      if (!p.active) throw new ApiError(409, `${p.number} is archived, so it can't be planned.`);
      const l = level(store(body.storeId).id, p.id, true)!;
      take(l, body.quantity);
      l.reserved = round(l.reserved + body.quantity);
      lines.push({ id: nextId('pl'), workOrderId, partId: p.id, storeId: l.storeId, planned: body.quantity, used: null, state: 'planned', issued: 0, addedByName: ME, addedAt: now().toISOString() });
      return woParts(workOrderId);
    },
    updatePartLine: async (workOrderId, lineId, body) => {
      const x = line(workOrderId, lineId);
      await changeable(workOrderId, x);
      const p = part(x.partId);
      const l = level(x.storeId, x.partId, true)!;
      if (body.usedQuantity !== null) {
        checkQty('usedQuantity', body.usedQuantity, p.unit, true);
        if (body.usedQuantity > x.planned) {
          l.reserved = round(l.reserved - x.planned);
          try {
            take(l, body.usedQuantity);
          } finally {
            l.reserved = round(l.reserved + x.planned);
          }
        }
        l.reserved = round(l.reserved - x.planned);
        if (body.usedQuantity > 0) record('issue', l, -body.usedQuantity, `Used on ${(await workOrder(workOrderId)).number}`, { workOrderId, workOrderNumber: (await workOrder(workOrderId)).number });
        Object.assign(x, { used: body.usedQuantity, issued: body.usedQuantity, state: body.usedQuantity > 0 ? 'issued' : 'released' });
      } else if (body.quantity !== null) {
        checkQty('quantity', body.quantity, p.unit);
        l.reserved = round(l.reserved - x.planned);
        try {
          take(l, body.quantity);
        } catch (e) {
          l.reserved = round(l.reserved + x.planned);
          throw e;
        }
        l.reserved = round(l.reserved + body.quantity);
        x.planned = body.quantity;
      }
      return woParts(workOrderId);
    },
    removePartLine: async (workOrderId, lineId) => {
      const x = line(workOrderId, lineId);
      await changeable(workOrderId, x);
      const l = level(x.storeId, x.partId)!;
      l.reserved = round(l.reserved - x.planned);
      lines.splice(lines.indexOf(x), 1);
      return woParts(workOrderId);
    },
    purchases: async (q) => {
      const rows = purchases.filter((r) => (!q.status || r.status === q.status) && (!q.storeId || r.storeId === q.storeId)).sort((a, b) => b.number.localeCompare(a.number));
      return { items: rows.slice((q.page - 1) * q.pageSize, q.page * q.pageSize).map(purchaseOut), total: rows.length, page: q.page, pageSize: q.pageSize };
    },
    purchase: async (id) => purchaseOut(findPurchase(id)),
    createPurchase: async (body) => {
      const r: StoredPurchase = {
        id: nextId('pr'), number: `PR-${String(purchases.length + 1).padStart(6, '0')}`, storeId: body.storeId, status: 'draft', lines: purchaseLines(body), note: body.note.trim(),
        requestedByName: ME, decidedByName: null, rejectReason: null, createdAt: now().toISOString(), updatedAt: now().toISOString(), submittedAt: null, decidedAt: null, receivedAt: null,
      };
      purchases.push(r);
      return purchaseOut(r);
    },
    updatePurchase: async (id, body) => {
      const r = findPurchase(id);
      const reason = purchaseOut(r).cannotEditReason;
      if (reason) throw new ApiError(409, reason);
      Object.assign(r, { storeId: body.storeId, lines: purchaseLines(body), note: body.note.trim(), updatedAt: now().toISOString() });
      return purchaseOut(r);
    },
    actOnPurchase: async (id, action) => {
      const r = findPurchase(id);
      decide(r, action);
      const at = now().toISOString();
      if (action === 'submit') Object.assign(r, { status: 'submitted', submittedAt: at });
      if (action === 'approve') Object.assign(r, { status: 'approved', decidedAt: at, decidedByName: ME });
      if (action === 'receive') {
        for (const x of r.lines) record('receive', level(r.storeId, x.part.id, true)!, x.quantity, `Received on ${r.number}`, { unitCost: x.unitCost, purchaseRequestId: r.id });
        Object.assign(r, { status: 'received', receivedAt: at });
      }
      r.updatedAt = at;
      return purchaseOut(r);
    },
    rejectPurchase: async (id, reason) => {
      const r = findPurchase(id);
      decide(r, 'reject');
      if (!reason.trim()) throw invalid({ reason: ['Say why, so the requester can fix it.'] });
      Object.assign(r, { status: 'rejected', rejectReason: reason.trim(), decidedAt: now().toISOString(), decidedByName: ME, updatedAt: now().toISOString() });
      return purchaseOut(r);
    },
  };
}

function round(n: number): number {
  return Math.round(n * 1000) / 1000;
}
