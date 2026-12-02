/**
 * The Inventory service, from docs/contracts/inventory.openapi.json.
 * Gateway: <EXPO_PUBLIC_API_URL>/api/inventory/... Inventory owns the part lines on work orders.
 */
import { createHttp, NotFoundError, type Fetch, type TokenSource } from './http';

export type PartRef = { id: string; number: string; name: string; unit: string };
export type StoreRef = { id: string; name: string; siteId: string };

export type Part = PartRef & {
  description: string;
  category: string;
  active: boolean;
  onHand: number;
  reserved: number;
  available: number;
};

export type StockLevel = {
  part: PartRef;
  store: StoreRef;
  onHand: number;
  reserved: number;
  available: number;
  bin: string;
  low: boolean;
};

export type PartLineState = 'planned' | 'issued' | 'released';

export type PartLine = {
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
};

export type WorkOrderParts = { workOrderId: string; number: string; lines: PartLine[]; cannotPlanReason: string | null };

/** A change to a work order's parts made on the phone; saved in the offline queue first, like the job's own changes. */
export type PartChange =
  | {
      kind: 'part.plan';
      workOrderId: string;
      number: string;
      /** Stands in for the line until the server gives it an id. */
      localId: string;
      part: PartRef;
      store: StoreRef;
      quantity: number;
    }
  | { kind: 'part.use'; workOrderId: string; number: string; lineId: string; partNumber: string; usedQuantity: number }
  | { kind: 'part.remove'; workOrderId: string; number: string; lineId: string; partNumber: string };

export interface InventoryApi {
  searchParts(term: string): Promise<Part[]>;
  /** The part whose number is exactly `number` (ignoring case), for a scanned part label. */
  findPartByNumber(number: string): Promise<Part | null>;
  getPart(id: string): Promise<Part | null>;
  /** Stock of a part in each store, optionally only at one site. */
  stock(partId: string, siteId?: string | null): Promise<StockLevel[]>;
  workOrderParts(workOrderId: string): Promise<WorkOrderParts>;
  /** Sends one queued change. A refusal throws RefusedError and friends with the server's sentence. */
  send(change: PartChange): Promise<void>;
}

const wholeUnits = ['each', 'ea', 'pc', 'pcs'];

/** True for units counted in whole numbers (each, ea, pc, pcs). */
export function isWholeUnit(unit: string): boolean {
  return wholeUnits.includes(unit.trim().toLowerCase());
}

/** "each" is counted in whole numbers; other units allow up to 3 decimals. "8,4" is read as 8.4. */
export function parseQuantity(text: string, unit: string): { value: number } | { problem: string } {
  const t = text.trim().replace(',', '.');
  if (t === '') return { problem: 'Enter a quantity.' };
  const whole = isWholeUnit(unit);
  const pattern = whole ? /^\d+$/ : /^\d+(\.\d{1,3})?$/;
  if (!pattern.test(t)) {
    return { problem: whole ? 'Use a whole number, like 2.' : `Use a number with up to 3 decimals, like 1.25 ${unit}.` };
  }
  return { value: Number(t) };
}

export function formatQuantity(value: number, unit: string): string {
  return isWholeUnit(unit) ? `${Math.round(value)} ${unit}` : `${Number(value.toFixed(3))} ${unit}`;
}

export function createInventoryApi(apiUrl: string, getToken: TokenSource, fetchImpl?: Fetch): InventoryApi {
  const request = createHttp(apiUrl, '/api/inventory', getToken, fetchImpl);
  const lines = (woId: string) => `/work-orders/${encodeURIComponent(woId)}/parts`;

  return {
    async searchParts(term) {
      const page = await request<{ items: Part[] }>(`/parts?search=${encodeURIComponent(term.trim())}&pageSize=20`);
      return page.items;
    },
    async findPartByNumber(number) {
      const wanted = number.trim().toUpperCase();
      const page = await request<{ items: Part[] }>(`/parts?search=${encodeURIComponent(number.trim())}&pageSize=20`);
      return page.items.find((p) => p.number.toUpperCase() === wanted) ?? null;
    },
    async getPart(id) {
      try {
        return await request<Part>(`/parts/${encodeURIComponent(id)}`);
      } catch (error) {
        if (error instanceof NotFoundError) return null;
        throw error;
      }
    },
    stock: (partId, siteId) =>
      request<StockLevel[]>(`/stock?partId=${encodeURIComponent(partId)}${siteId ? `&siteId=${encodeURIComponent(siteId)}` : ''}`),
    workOrderParts: (woId) => request<WorkOrderParts>(lines(woId)),
    async send(change) {
      switch (change.kind) {
        case 'part.plan':
          await request(lines(change.workOrderId), {
            method: 'POST',
            body: JSON.stringify({ partId: change.part.id, storeId: change.store.id, quantity: change.quantity }),
          });
          return;
        case 'part.use':
          await request(`${lines(change.workOrderId)}/${encodeURIComponent(change.lineId)}`, {
            method: 'PUT',
            body: JSON.stringify({ usedQuantity: change.usedQuantity }),
          });
          return;
        case 'part.remove':
          await request(`${lines(change.workOrderId)}/${encodeURIComponent(change.lineId)}`, { method: 'DELETE' });
          return;
      }
    },
  };
}
