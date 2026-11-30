/** Global search (docs/search.md, docs/contracts/search.openapi.json). Gateway prefix /api/search. */
import { createHttp, queryString, type TokenSource } from '../../../../shared/api/http';

export type SearchType = 'asset' | 'work_order' | 'part';
export interface SearchResult { type: SearchType | string; id: string; title: string; subtitle: string; link: string; siteName: string | null }
export interface SearchResponse { items: SearchResult[]; indexing: boolean }
export interface SearchApi { search(q: string, limit?: number): Promise<SearchResponse> }

export const SEARCH_GROUPS: { type: SearchType; label: string }[] = [
  { type: 'asset', label: 'Assets' },
  { type: 'work_order', label: 'Work orders' },
  { type: 'part', label: 'Parts' },
];

export function createSearchApi(gatewayUrl: string, getToken: TokenSource): SearchApi {
  const request = createHttp(`${gatewayUrl.replace(/\/$/, '')}/api/search`, getToken);
  return { search: (q, limit = 20) => request(`/search${queryString({ q, limit })}`) };
}
