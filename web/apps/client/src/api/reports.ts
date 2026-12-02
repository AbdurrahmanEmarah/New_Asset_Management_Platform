/**
 * Reports and exports (docs/reports.md). Each lives in the service that owns the data:
 * Work Orders (/api/workorders/reports/*), Inventory (/api/inventory/reports/*, /movements/export)
 * and Assets (/api/assets/assets/export). Periods are UTC days, both included.
 */
import { createDownload, createHttp, queryString, type FileDownload, type TokenSource } from '../../../../shared/api/http';
import type { MovementKind } from './inventory';
import type { WorkOrderStatus } from './workorders';

export type FileFormat = 'csv' | 'xlsx';
export interface Period { from: string; to: string }

export interface WorkOrderReportRow {
  id: string; number: string; title: string; status: WorkOrderStatus; priority: string; planned: boolean;
  assetId: string; assetTag: string; assetName: string; assetType: string; siteId: string | null; siteName: string;
  requesterName: string; assigneeName: string | null; createdAt: string; dueOn: string | null; completedAt: string | null; closedAt: string | null;
  labourMinutes: number; hoursOnHold: number;
}
export interface WorkOrderReportPage { items: WorkOrderReportRow[]; total: number; page: number; pageSize: number }
export interface WorkOrderReportQuery extends Period { siteId: string | null; status: WorkOrderStatus | null; assetTypeId: string | null; page: number; pageSize: number }
export interface PmComplianceRow { siteId: string | null; siteName: string; month: string; due: number; onTime: number; late: number; missed: number; pending: number; compliancePercent: number | null }
export interface MttrRow { assetTypeId: string; assetType: string; repairs: number; meanHours: number; maxHours: number }
export interface DowntimeRow { assetId: string; assetTag: string; assetName: string; assetType: string; siteId: string | null; siteName: string; holds: number; hoursOnHold: number }
export interface StoreValuation { storeId: string; storeName: string; siteId: string; siteName: string; parts: number; value: number }
export type UsageGroup = 'work_order' | 'asset' | 'part';
export interface PartsUsageRow { key: string; label: string; assetTag: string | null; workOrders: number; lines: number; quantity: number; value: number }
export interface AssetExportQuery { typeId: string | null; siteId: string | null; status: string | null; parentId?: string | null; search: string; includeRetired: boolean }
export interface MovementExportQuery { storeId: string | null; partId: string | null; workOrderId?: string | null; kind: MovementKind | null; from?: string | null; to?: string | null }

export interface ReportsApi {
  workOrders(q: WorkOrderReportQuery): Promise<WorkOrderReportPage>;
  workOrdersFile(q: Omit<WorkOrderReportQuery, 'page' | 'pageSize'>, format: FileFormat): Promise<FileDownload>;
  pmCompliance(p: Period, siteId: string | null): Promise<PmComplianceRow[]>;
  mttr(p: Period, siteId: string | null): Promise<MttrRow[]>;
  downtime(p: Period, siteId: string | null): Promise<DowntimeRow[]>;
  stockValuation(siteId: string | null): Promise<StoreValuation[]>;
  stockValuationFile(siteId: string | null, format: FileFormat): Promise<FileDownload>;
  partsUsage(p: Period, groupBy: UsageGroup, siteId: string | null): Promise<PartsUsageRow[]>;
  partsUsageFile(p: Period, groupBy: UsageGroup, siteId: string | null, format: FileFormat): Promise<FileDownload>;
  assetsFile(q: AssetExportQuery, format: FileFormat): Promise<FileDownload>;
  movementsFile(q: MovementExportQuery, format: FileFormat): Promise<FileDownload>;
}

export function createReportsApi(gatewayUrl: string, getToken: TokenSource): ReportsApi {
  const base = gatewayUrl.replace(/\/$/, '');
  const wo = createHttp(`${base}/api/workorders`, getToken);
  const inv = createHttp(`${base}/api/inventory`, getToken);
  const woFile = createDownload(`${base}/api/workorders`, getToken);
  const invFile = createDownload(`${base}/api/inventory`, getToken);
  const assetFile = createDownload(`${base}/api/assets`, getToken);
  const today = () => new Date().toISOString().slice(0, 10);
  return {
    workOrders: (q) => wo(`/reports/work-orders${queryString({ ...q })}`),
    workOrdersFile: (q, format) => woFile(`/reports/work-orders${queryString({ ...q, format })}`, `work-orders-${today()}.${format}`),
    pmCompliance: (p, siteId) => wo(`/reports/pm-compliance${queryString({ ...p, siteId })}`),
    mttr: (p, siteId) => wo(`/reports/mttr${queryString({ ...p, siteId })}`),
    downtime: (p, siteId) => wo(`/reports/downtime${queryString({ ...p, siteId })}`),
    stockValuation: (siteId) => inv(`/reports/stock-valuation${queryString({ siteId })}`),
    stockValuationFile: (siteId, format) => invFile(`/reports/stock-valuation${queryString({ siteId, format })}`, `stock-valuation-${today()}.${format}`),
    partsUsage: (p, groupBy, siteId) => inv(`/reports/parts-usage${queryString({ ...p, groupBy, siteId })}`),
    partsUsageFile: (p, groupBy, siteId, format) => invFile(`/reports/parts-usage${queryString({ ...p, groupBy, siteId, format })}`, `parts-usage-${today()}.${format}`),
    assetsFile: (q, format) => assetFile(`/assets/export${queryString({ ...q, search: q.search.trim(), format })}`, `assets-${today()}.${format}`),
    movementsFile: (q, format) => invFile(`/movements/export${queryString({ ...q, format })}`, `stock-movements-${today()}.${format}`),
  };
}

/** The last 12 months up to today: from the same day a year ago plus one, to today (UTC days). */
export function lastTwelveMonths(today: Date): Period {
  const to = today.toISOString().slice(0, 10);
  const from = new Date(Date.UTC(today.getUTCFullYear() - 1, today.getUTCMonth(), today.getUTCDate() + 1)).toISOString().slice(0, 10);
  return { from, to };
}

/** Why a period can't be used, or null: both days set, in order, at most 3 years. */
export function periodProblem(p: Period): string | null {
  if (!p.from || !p.to) return 'Choose both a start and an end day.';
  if (p.from > p.to) return 'The start must be on or before the end.';
  const from = new Date(`${p.from}T00:00:00Z`);
  const limit = new Date(Date.UTC(from.getUTCFullYear() + 3, from.getUTCMonth(), from.getUTCDate()));
  if (new Date(`${p.to}T00:00:00Z`) >= limit) return 'Choose a period of 3 years or less.';
  return null;
}
