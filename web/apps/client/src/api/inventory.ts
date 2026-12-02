/**
 * Inventory: parts, stores, stock levels, the movement ledger, purchase requests and parts on work orders.
 * Source of truth: docs/contracts/inventory.openapi.json (Backend). Gateway prefix /api/inventory.
 */
import { createHttp, type TokenSource } from '../../../../shared/api/http';
import type { StatusKind } from '../../../../shared/ui';

export const INVENTORY_READ = 'inventory.read';
export const INVENTORY_MANAGE = 'inventory.manage';
export const PURCHASING_APPROVE = 'purchasing.approve';

export interface PartRef { id: string; number: string; name: string; unit: string }
export interface StoreRef { id: string; name: string; siteId: string }

export interface Part {
  id: string;
  number: string;
  name: string;
  description: string;
  unit: string;
  category: string;
  compatibleTypeIds: string[];
  unitCost: number;
  active: boolean;
  /** Totals over the stores the caller can see. */
  onHand: number;
  reserved: number;
  available: number;
  updatedAt: string;
  version: number;
  cannotArchiveReason: string | null;
}
export interface PartPage { items: Part[]; total: number; page: number; pageSize: number }
export interface PartInput { number: string; name: string; description: string; unit: string; category: string; compatibleTypeIds: string[]; unitCost: number }
export interface PartQuery { search: string; category: string | null; assetTypeId: string | null; active: boolean | null; page: number; pageSize: number }
export const ALL_PARTS: PartQuery = { search: '', category: null, assetTypeId: null, active: true, page: 1, pageSize: 25 };

export interface Store { id: string; siteId: string; siteName: string; name: string; active: boolean; parts: number; lowParts: number }
export interface StoreInput { siteId: string; name: string; active: boolean }

export interface StockLevel {
  part: PartRef;
  store: StoreRef;
  onHand: number;
  reserved: number;
  available: number;
  minLevel: number;
  reorderQuantity: number;
  bin: string;
  low: boolean;
  updatedAt: string;
}
export interface StockQuery { storeId?: string | null; partId?: string | null; siteId?: string | null; low?: boolean }
export interface StockSettings { minLevel: number; reorderQuantity: number; bin: string }

export type MovementKind = 'receive' | 'issue' | 'return' | 'adjust' | 'transfer_out' | 'transfer_in';
export interface Movement {
  id: string;
  at: string;
  kind: MovementKind;
  part: PartRef;
  store: StoreRef;
  /** Signed: negative when stock left the store. */
  quantity: number;
  onHandAfter: number;
  unitCost: number | null;
  reason: string;
  workOrderId: string | null;
  workOrderNumber: string | null;
  purchaseRequestId: string | null;
  transferId: string | null;
  byName: string;
}
export interface MovementPage { items: Movement[]; total: number; page: number; pageSize: number }
export interface MovementQuery { storeId: string | null; partId: string | null; workOrderId: string | null; kind: MovementKind | null; page: number; pageSize: number }
export const ALL_MOVEMENTS: MovementQuery = { storeId: null, partId: null, workOrderId: null, kind: null, page: 1, pageSize: 25 };
export interface StockChange { levels: StockLevel[]; movements: Movement[] }

export interface ReceiveInput { storeId: string; partId: string; quantity: number; unitCost: number | null; note: string | null }
export interface IssueInput { storeId: string; partId: string; quantity: number; workOrderId: string | null; note: string | null }
/** Either countedQuantity (what's on the shelf) or change (+/-), with a reason. */
export interface AdjustInput { storeId: string; partId: string; countedQuantity: number | null; change: number | null; reason: string }
export interface TransferInput { fromStoreId: string; toStoreId: string; partId: string; quantity: number; note: string | null }

export type PartLineState = 'planned' | 'issued' | 'released';
export interface PartLine {
  id: string;
  workOrderId: string;
  part: PartRef;
  store: StoreRef;
  planned: number;
  used: number | null;
  state: PartLineState;
  issued: number;
  addedByName: string;
  addedAt: string;
  cannotChangeReason: string | null;
}
export interface WorkOrderParts { workOrderId: string; number: string; lines: PartLine[]; cannotPlanReason: string | null }

export type PurchaseStatus = 'draft' | 'submitted' | 'approved' | 'rejected' | 'received';
export type PurchaseAction = 'submit' | 'approve' | 'reject' | 'receive';
export interface PurchaseLine { part: PartRef; quantity: number; unitCost: number; total: number }
export interface PurchaseRequest {
  id: string;
  number: string;
  store: StoreRef;
  status: PurchaseStatus;
  lines: PurchaseLine[];
  total: number;
  note: string;
  requestedByName: string;
  decidedByName: string | null;
  rejectReason: string | null;
  createdAt: string;
  updatedAt: string;
  submittedAt: string | null;
  decidedAt: string | null;
  receivedAt: string | null;
  cannotEditReason: string | null;
  actions: { action: PurchaseAction | string; cannotReason: string | null }[];
}
export interface PurchasePage { items: PurchaseRequest[]; total: number; page: number; pageSize: number }
export interface PurchaseLineInput { partId: string; quantity: number; unitCost: number }
export interface PurchaseInput { storeId: string; lines: PurchaseLineInput[]; note: string }

export interface InventoryApi {
  parts(q: PartQuery): Promise<PartPage>;
  part(id: string): Promise<Part>;
  createPart(body: PartInput): Promise<Part>;
  updatePart(id: string, body: PartInput): Promise<Part>;
  archivePart(id: string): Promise<Part>;
  restorePart(id: string): Promise<Part>;
  stores(siteId?: string | null): Promise<Store[]>;
  createStore(body: StoreInput): Promise<Store>;
  updateStore(id: string, body: StoreInput): Promise<Store>;
  stock(q: StockQuery): Promise<StockLevel[]>;
  configureStock(storeId: string, partId: string, body: StockSettings): Promise<StockLevel>;
  movements(q: MovementQuery): Promise<MovementPage>;
  receive(body: ReceiveInput): Promise<StockChange>;
  issue(body: IssueInput): Promise<StockChange>;
  returnParts(body: IssueInput): Promise<StockChange>;
  adjust(body: AdjustInput): Promise<StockChange>;
  transfer(body: TransferInput): Promise<StockChange>;
  workOrderParts(workOrderId: string): Promise<WorkOrderParts>;
  planPart(workOrderId: string, body: { partId: string; storeId: string; quantity: number }): Promise<WorkOrderParts>;
  updatePartLine(workOrderId: string, lineId: string, body: { quantity: number | null; usedQuantity: number | null }): Promise<WorkOrderParts>;
  removePartLine(workOrderId: string, lineId: string): Promise<WorkOrderParts>;
  purchases(q: { status: PurchaseStatus | null; storeId: string | null; page: number; pageSize: number }): Promise<PurchasePage>;
  purchase(id: string): Promise<PurchaseRequest>;
  createPurchase(body: PurchaseInput): Promise<PurchaseRequest>;
  updatePurchase(id: string, body: PurchaseInput): Promise<PurchaseRequest>;
  actOnPurchase(id: string, action: 'submit' | 'approve' | 'receive'): Promise<PurchaseRequest>;
  rejectPurchase(id: string, reason: string): Promise<PurchaseRequest>;
}

export function createInventoryApi(gatewayUrl: string, getToken: TokenSource): InventoryApi {
  const request = createHttp(`${gatewayUrl.replace(/\/$/, '')}/api/inventory`, getToken);
  const send = <T,>(method: string, path: string, body?: unknown) =>
    request<T>(path, { method, body: body === undefined ? undefined : JSON.stringify(body) });
  const qs = (o: Record<string, string | number | boolean | null | undefined>) => {
    const p = new URLSearchParams();
    for (const [k, v] of Object.entries(o)) if (v !== null && v !== undefined && v !== '') p.set(k, String(v));
    const s = p.toString();
    return s ? `?${s}` : '';
  };

  return {
    parts: (q) => request(`/parts${qs({ search: q.search.trim(), category: q.category, assetTypeId: q.assetTypeId, active: q.active, page: q.page, pageSize: q.pageSize })}`),
    part: (id) => request(`/parts/${id}`),
    createPart: (body) => send('POST', '/parts', body),
    updatePart: (id, body) => send('PUT', `/parts/${id}`, body),
    archivePart: (id) => send('POST', `/parts/${id}/archive`),
    restorePart: (id) => send('POST', `/parts/${id}/restore`),
    stores: (siteId) => request(`/stores${qs({ siteId })}`),
    createStore: (body) => send('POST', '/stores', body),
    updateStore: (id, body) => send('PUT', `/stores/${id}`, body),
    stock: (q) => request(`/stock${qs({ storeId: q.storeId, partId: q.partId, siteId: q.siteId, low: q.low || null })}`),
    configureStock: (storeId, partId, body) => send('PUT', `/stock/${storeId}/${partId}`, body),
    movements: (q) => request(`/movements${qs({ storeId: q.storeId, partId: q.partId, workOrderId: q.workOrderId, kind: q.kind, page: q.page, pageSize: q.pageSize })}`),
    receive: (body) => send('POST', '/movements/receive', body),
    issue: (body) => send('POST', '/movements/issue', body),
    returnParts: (body) => send('POST', '/movements/return', body),
    adjust: (body) => send('POST', '/movements/adjust', body),
    transfer: (body) => send('POST', '/movements/transfer', body),
    workOrderParts: (id) => request(`/work-orders/${id}/parts`),
    planPart: (id, body) => send('POST', `/work-orders/${id}/parts`, body),
    updatePartLine: (id, lineId, body) => send('PUT', `/work-orders/${id}/parts/${lineId}`, body),
    removePartLine: (id, lineId) => send('DELETE', `/work-orders/${id}/parts/${lineId}`),
    purchases: (q) => request(`/purchase-requests${qs({ status: q.status, storeId: q.storeId, page: q.page, pageSize: q.pageSize })}`),
    purchase: (id) => request(`/purchase-requests/${id}`),
    createPurchase: (body) => send('POST', '/purchase-requests', body),
    updatePurchase: (id, body) => send('PUT', `/purchase-requests/${id}`, body),
    actOnPurchase: (id, action) => send('POST', `/purchase-requests/${id}/${action}`),
    rejectPurchase: (id, reason) => send('POST', `/purchase-requests/${id}/reject`, { reason }),
  };
}

/** "each" counts whole parts; other units allow up to 3 decimal places. */
export function isWholeUnit(unit: string): boolean {
  return unit.trim().toLowerCase() === 'each';
}

const qtyFmt = new Intl.NumberFormat('en-US', { maximumFractionDigits: 3 });
/** "12", "2.5 kg", "1,200 each" → numbers with up to 3 decimals; the unit only when asked. */
export function formatQty(n: number, unit?: string): string {
  return unit ? `${qtyFmt.format(n)} ${unit}` : qtyFmt.format(n);
}

const moneyFmt = new Intl.NumberFormat('en-US', { minimumFractionDigits: 2, maximumFractionDigits: 2 });
export function formatMoney(n: number): string {
  return moneyFmt.format(n);
}

/**
 * Parses a quantity typed by a person. Returns the number, or a sentence saying how to fix it.
 * allowNegative is for adjustments by change; allowZero for counted quantities.
 */
export function parseQty(text: string, unit: string, options: { allowNegative?: boolean; allowZero?: boolean } = {}): number | string {
  const t = text.trim();
  if (!t) return 'Enter a quantity.';
  if (!/^[-+]?\d+(\.\d+)?$/.test(t)) return 'Enter a number, e.g. 4 or 2.5.';
  const n = Number(t);
  if (n < 0 && !options.allowNegative) return 'Enter a quantity of 0 or more.';
  if (n === 0 && !options.allowZero) return options.allowNegative ? 'Enter a change other than 0.' : 'Enter a quantity above 0.';
  if (isWholeUnit(unit) && !Number.isInteger(n)) return 'This part is counted in whole units (each). Enter a whole number.';
  if ((t.split('.')[1]?.length ?? 0) > 3) return 'Use up to 3 decimal places.';
  return n;
}

export const MOVEMENT_LABELS: Record<MovementKind, string> = {
  receive: 'Received',
  issue: 'Issued',
  return: 'Returned',
  adjust: 'Adjusted',
  transfer_out: 'Transferred out',
  transfer_in: 'Transferred in',
};

export const PURCHASE_STATUS: Record<PurchaseStatus, { label: string; kind: StatusKind }> = {
  draft: { label: 'Draft', kind: 'none' },
  submitted: { label: 'Submitted', kind: 'info' },
  approved: { label: 'Approved', kind: 'ok' },
  rejected: { label: 'Rejected', kind: 'fault' },
  received: { label: 'Received', kind: 'none' },
};

export const PURCHASE_ACTION_LABELS: Record<PurchaseAction, string> = {
  submit: 'Submit for approval',
  approve: 'Approve',
  reject: 'Reject',
  receive: 'Mark received',
};

export const LINE_STATE: Record<PartLineState, { label: string; kind: StatusKind }> = {
  planned: { label: 'Planned', kind: 'info' },
  issued: { label: 'Issued', kind: 'ok' },
  released: { label: 'Released', kind: 'none' },
};
