/** In-memory search shaped like the contract: every word must start a word of the result; accents and case ignored. */
import type { SearchApi, SearchResult } from './search';

const R = (type: string, id: string, title: string, subtitle: string, link: string, siteName: string | null): SearchResult => ({ type, id, title, subtitle, link, siteName });
const INDEX: SearchResult[] = [
  R('asset', 'a1', 'HVAC-000417 Chiller CH-2', 'HVAC unit · Plant room level 2', '/assets/a1', 'Tower B'),
  R('asset', 'a2', 'HVAC-000418 Chiller CH-3', 'HVAC unit · Plant room level 2', '/assets/a2', 'Tower B'),
  R('asset', 'a3', 'HVAC-000502 AHU-04 Lobby', 'HVAC unit · Lobby ceiling', '/assets/a3', 'HQ Tower'),
  R('asset', 'a5', 'VEH-000112 Fleet van V-112', 'Vehicle · Depot bay 3', '/assets/a5', 'North depot'),
  R('work_order', 'wo1', 'WO-000001 Water leak above the server room ceiling', 'Requested · Unassigned', '/work-orders/wo1', 'HQ Tower'),
  R('work_order', 'wo2', 'WO-000002 Condenser fan 2 vibration high', 'Assigned · Yusuf Rahman', '/work-orders/wo2', 'Tower B'),
  R('work_order', 'wo3', 'WO-000003 Quarterly chiller service', 'In progress · Yusuf Rahman', '/work-orders/wo3', 'Tower B'),
  R('work_order', 'wo4', 'WO-000004 10,000 km service', 'On hold · Yusuf Rahman', '/work-orders/wo4', 'North depot'),
  R('part', 'p1', 'FLT-2020 Air filter 20×20', 'Filters · each', '/inventory/parts/p1', null),
  R('part', 'p2', 'BLT-A42 V-belt A42', 'Belts · each', '/inventory/parts/p2', null),
  R('part', 'p3', 'REF-R410A Refrigerant R410A', 'Refrigerants · kg', '/inventory/parts/p3', null),
  R('part', 'p6', 'THM-100 Thermostat (old model)', 'Electrical · each · Archived', '/inventory/parts/p6', null),
];

const words = (s: string) => s.normalize('NFD').replace(/[̀-ͯ]/g, '').toLowerCase().split(/[\s\-_/·,()]+/).filter(Boolean);

export function createDemoSearchApi(options: { indexing?: boolean } = {}): SearchApi {
  return {
    search: async (q, limit = 20) => {
      const want = words(q);
      const hits = INDEX.filter((r) => {
        const have = words(`${r.title} ${r.subtitle}`);
        return want.every((w) => have.some((h) => h.startsWith(w)));
      });
      const title = (r: SearchResult) => (want.every((w) => words(r.title).some((h) => h.startsWith(w))) ? 0 : 1);
      return { items: structuredClone(hits.sort((a, b) => title(a) - title(b)).slice(0, limit)), indexing: options.indexing ?? false };
    },
  };
}
