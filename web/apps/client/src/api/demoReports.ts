/** Report data shaped like the contracts, for tests and the demo. Files are small CSV blobs. */
import type { FileDownload } from '../../../../shared/api/http';
import type { DowntimeRow, MttrRow, PartsUsageRow, PmComplianceRow, ReportsApi, StoreValuation, WorkOrderReportRow } from './reports';

const SITES = [{ id: 'hq', name: 'HQ Tower' }, { id: 'tower-b', name: 'Tower B' }, { id: 'north', name: 'North depot' }];

function months(from: string, to: string): string[] {
  const out: string[] = [];
  let y = Number(from.slice(0, 4));
  let m = Number(from.slice(5, 7));
  const end = to.slice(0, 7);
  while (`${y}-${String(m).padStart(2, '0')}` <= end && out.length < 36) {
    out.push(`${y}-${String(m).padStart(2, '0')}`);
    m += 1;
    if (m > 12) { m = 1; y += 1; }
  }
  return out;
}

const WO_ROWS: WorkOrderReportRow[] = [
  ['wo1', 'WO-000001', 'Water leak above the server room ceiling', 'requested', 'urgent', false, 'a3', 'HVAC-000502', 'AHU-04 Lobby', 'HVAC unit', 'hq', 'HQ Tower', null, '2026-11-26T08:00:00Z', '2026-11-29', null, 0, 0],
  ['wo2', 'WO-000002', 'Condenser fan 2 vibration high', 'assigned', 'high', false, 'a1', 'HVAC-000417', 'Chiller CH-2', 'HVAC unit', 'tower-b', 'Tower B', 'Yusuf Rahman', '2026-11-24T08:00:00Z', '2026-12-01', null, 0, 0],
  ['wo3', 'WO-000003', 'Quarterly chiller service', 'in_progress', 'normal', true, 'a1', 'HVAC-000417', 'Chiller CH-2', 'HVAC unit', 'tower-b', 'Tower B', 'Yusuf Rahman', '2026-11-18T08:00:00Z', '2026-11-25', null, 45, 0],
  ['wo4', 'WO-000004', '10,000 km service', 'on_hold', 'normal', true, 'a5', 'VEH-000112', 'Fleet van V-112', 'Vehicle', 'north', 'North depot', 'Yusuf Rahman', '2026-11-15T08:00:00Z', '2026-12-03', null, 30, 52.5],
  ['wo5', 'WO-000005', 'Replace thermostat', 'completed', 'low', false, 'a2', 'HVAC-000418', 'Chiller CH-3', 'HVAC unit', 'tower-b', 'Tower B', 'Yusuf Rahman', '2026-11-19T08:00:00Z', '2026-11-20', '2026-11-21T09:00:00Z', 90, 4],
].map(([id, number, title, status, priority, planned, assetId, assetTag, assetName, assetType, siteId, siteName, assigneeName, createdAt, dueOn, completedAt, labourMinutes, hoursOnHold]) => ({
  id, number, title, status, priority, planned, assetId, assetTag, assetName, assetType, siteId, siteName, requesterName: 'Mona Haddad', assigneeName,
  createdAt, dueOn, completedAt, closedAt: null, labourMinutes, hoursOnHold,
}) as WorkOrderReportRow);

const MTTR: MttrRow[] = [
  { assetTypeId: 't-hvac', assetType: 'HVAC unit', repairs: 14, meanHours: 26.4, maxHours: 96 },
  { assetTypeId: 't-veh', assetType: 'Vehicle', repairs: 5, meanHours: 51.2, maxHours: 120.5 },
  { assetTypeId: 't-it', assetType: 'IT equipment', repairs: 2, meanHours: 6.5, maxHours: 9 },
];
const DOWNTIME: DowntimeRow[] = [
  { assetId: 'a5', assetTag: 'VEH-000112', assetName: 'Fleet van V-112', assetType: 'Vehicle', siteId: 'north', siteName: 'North depot', holds: 2, hoursOnHold: 52.5 },
  { assetId: 'a1', assetTag: 'HVAC-000417', assetName: 'Chiller CH-2', assetType: 'HVAC unit', siteId: 'tower-b', siteName: 'Tower B', holds: 1, hoursOnHold: 18 },
  { assetId: 'a2', assetTag: 'HVAC-000418', assetName: 'Chiller CH-3', assetType: 'HVAC unit', siteId: 'tower-b', siteName: 'Tower B', holds: 1, hoursOnHold: 4 },
];
const VALUATION: StoreValuation[] = [
  { storeId: 'st-hq', storeName: 'HQ main store', siteId: 'hq', siteName: 'HQ Tower', parts: 2, value: 354 },
  { storeId: 'st-tb', storeName: 'Tower B plant room cage', siteId: 'tower-b', siteName: 'Tower B', parts: 3, value: 412.38 },
  { storeId: 'st-north', storeName: 'North depot stores', siteId: 'north', siteName: 'North depot', parts: 1, value: 372 },
];
const USAGE: Record<string, PartsUsageRow[]> = {
  work_order: [
    { key: 'wo3', label: 'WO-000003 Quarterly chiller service', assetTag: 'HVAC-000417', workOrders: 1, lines: 2, quantity: 2.8, value: 97.3 },
    { key: 'wo1', label: 'WO-000001 Water leak above the server room ceiling', assetTag: 'HVAC-000502', workOrders: 1, lines: 1, quantity: 6, value: 75 },
  ],
  asset: [
    { key: 'a1', label: 'Chiller CH-2', assetTag: 'HVAC-000417', workOrders: 1, lines: 2, quantity: 2.8, value: 97.3 },
    { key: 'a3', label: 'AHU-04 Lobby', assetTag: 'HVAC-000502', workOrders: 1, lines: 1, quantity: 6, value: 75 },
  ],
  part: [
    { key: 'p3', label: 'REF-R410A Refrigerant R410A', assetTag: null, workOrders: 1, lines: 2, quantity: 2.8, value: 97.3 },
    { key: 'p1', label: 'FLT-2020 Air filter 20×20', assetTag: null, workOrders: 1, lines: 1, quantity: 6, value: 75 },
  ],
};

const file = (fileName: string, format: string): FileDownload => ({ blob: new Blob(['demo'], { type: format === 'csv' ? 'text/csv' : 'application/octet-stream' }), fileName });

export function createDemoReportsApi(): ReportsApi {
  return {
    workOrders: async (q) => {
      const rows = WO_ROWS.filter((r) => (!q.siteId || r.siteId === q.siteId) && (!q.status || r.status === q.status) && (!q.assetTypeId || (q.assetTypeId === 't-hvac' ? r.assetType === 'HVAC unit' : q.assetTypeId === 't-veh' ? r.assetType === 'Vehicle' : false))
        && r.createdAt.slice(0, 10) >= q.from && r.createdAt.slice(0, 10) <= q.to);
      return { items: structuredClone(rows.slice((q.page - 1) * q.pageSize, q.page * q.pageSize)), total: rows.length, page: q.page, pageSize: q.pageSize };
    },
    workOrdersFile: async (_q, format) => file(`work-orders.${format}`, format),
    pmCompliance: async (p, siteId) => {
      const out: PmComplianceRow[] = [];
      for (const s of SITES.filter((x) => !siteId || x.id === siteId)) {
        months(p.from, p.to).forEach((month, i) => {
          const due = 4 + ((i + s.name.length) % 4);
          const late = (i + s.id.length) % 3 === 0 ? 1 : 0;
          const missed = (i * 7 + s.name.length) % 5 === 0 ? 1 : 0;
          const pending = month >= '2026-11' ? 1 : 0;
          const onTime = due - late - missed - pending;
          out.push({ siteId: s.id, siteName: s.name, month, due, onTime, late, missed, pending, compliancePercent: due - pending ? Math.round((onTime / (due - pending)) * 1000) / 10 : null });
        });
      }
      return out;
    },
    mttr: async () => structuredClone(MTTR),
    downtime: async (_p, siteId) => structuredClone(DOWNTIME.filter((d) => !siteId || d.siteId === siteId)),
    stockValuation: async (siteId) => structuredClone(VALUATION.filter((v) => !siteId || v.siteId === siteId)),
    stockValuationFile: async (_s, format) => file(`stock-valuation.${format}`, format),
    partsUsage: async (_p, groupBy) => structuredClone(USAGE[groupBy] ?? []),
    partsUsageFile: async (_p, _g, _s, format) => file(`parts-usage.${format}`, format),
    assetsFile: async (_q, format) => file(`assets.${format}`, format),
    movementsFile: async (_q, format) => file(`stock-movements.${format}`, format),
  };
}
