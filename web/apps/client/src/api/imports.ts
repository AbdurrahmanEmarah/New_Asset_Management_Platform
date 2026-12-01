/**
 * Asset import (docs/contracts/assets.openapi.json): template per asset type, upload for a preview with
 * per-cell errors, then commit. Gateway prefix /api/assets.
 */
import { createDownload, createHttp, type FileDownload, type TokenSource } from '../../../../shared/api/http';
import type { FileFormat } from './reports';

export const IMPORT_MAX_BYTES = 10 * 1024 * 1024;
export const IMPORT_MAX_ROWS = 5000;

export interface ImportRow {
  /** The line in the file (the header is line 1). */
  line: number;
  values: Record<string, string>;
  /** By column: a sentence saying how to fix the cell. "" or "_row" for problems with the whole row. */
  errors: Record<string, string>;
}
export interface AssetImport {
  id: string;
  typeId: string;
  typeName: string;
  fileName: string;
  status: 'preview' | 'committed';
  columns: string[];
  /** Columns the type doesn't have; they're ignored. */
  unknown: string[];
  rows: ImportRow[];
  valid: number;
  invalid: number;
  created: number;
  cannotCommitReason: string | null;
  createdAt: string;
  committedAt: string | null;
}

export interface ImportsApi {
  template(typeId: string, format: FileFormat): Promise<FileDownload>;
  upload(typeId: string, file: File): Promise<AssetImport>;
  get(id: string): Promise<AssetImport>;
  commit(id: string): Promise<AssetImport>;
}

export function createImportsApi(gatewayUrl: string, getToken: TokenSource): ImportsApi {
  const base = `${gatewayUrl.replace(/\/$/, '')}/api/assets`;
  const request = createHttp(base, getToken);
  const download = createDownload(base, getToken);
  return {
    template: (typeId, format) => download(`/types/${typeId}/import-template?format=${format}`, `import-template.${format}`),
    upload: (typeId, file) => {
      const form = new FormData();
      form.append('file', file);
      form.append('typeId', typeId);
      return request('/imports', { method: 'POST', body: form });
    },
    get: (id) => request(`/imports/${id}`),
    commit: (id) => request(`/imports/${id}/commit`, { method: 'POST' }),
  };
}
