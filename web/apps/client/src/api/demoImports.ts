/** An in-memory import shaped like the contract: reads a small CSV, checks each cell, then "creates" the valid rows. */
import { ApiError } from '../../../../shared/api/http';
import { IMPORT_MAX_BYTES, IMPORT_MAX_ROWS, type AssetImport, type ImportRow, type ImportsApi } from './imports';

const TYPES: Record<string, { name: string; columns: string[]; statuses: string[] }> = {
  't-hvac': { name: 'HVAC unit', columns: ['name', 'status', 'site', 'location', 'parent', 'manufacturer', 'capacity_kw', 'installed_on'], statuses: ['in_service', 'service_due', 'out_of_service'] },
  't-veh': { name: 'Vehicle', columns: ['name', 'status', 'site', 'location', 'parent', 'registration', 'odometer_km'], statuses: ['in_service', 'workshop'] },
};
const SITES = ['HQ', 'TWB', 'NDP', 'WH1'];

/** Splits CSV text into rows of cells (quotes and doubled quotes handled). */
export function parseCsv(text: string): string[][] {
  const rows: string[][] = [];
  let row: string[] = [];
  let cell = '';
  let quoted = false;
  const t = text.replace(/^\uFEFF/, '');
  for (let i = 0; i < t.length; i++) {
    const c = t[i]!;
    if (quoted) {
      if (c === '"' && t[i + 1] === '"') { cell += '"'; i++; } else if (c === '"') quoted = false; else cell += c;
    } else if (c === '"') quoted = true;
    else if (c === ',') { row.push(cell); cell = ''; } else if (c === '\n' || c === '\r') {
      if (c === '\r' && t[i + 1] === '\n') i++;
      row.push(cell); rows.push(row); row = []; cell = '';
    } else cell += c;
  }
  if (cell || row.length) { row.push(cell); rows.push(row); }
  return rows.filter((r) => r.some((x) => x.trim()));
}

function readText(file: File): Promise<string> {
  if (typeof file.text === 'function') return file.text();
  return new Promise((resolve, reject) => {
    const reader = new FileReader();
    reader.onload = () => resolve(String(reader.result));
    reader.onerror = () => reject(new Error('The file could not be read.'));
    reader.readAsText(file);
  });
}

export function createDemoImportsApi(options: { now?: () => Date } = {}): ImportsApi {
  const now = options.now ?? (() => new Date());
  const imports = new Map<string, AssetImport>();
  let seq = 0;
  const out = (i: AssetImport) => structuredClone(i);
  return {
    template: async (typeId, format) => {
      const t = TYPES[typeId];
      if (!t) throw new ApiError(404, 'No asset type has this id.');
      return { blob: new Blob([t.columns.join(',')], { type: 'text/csv' }), fileName: `${t.name.toLowerCase().replace(/\s+/g, '-')}-import.${format}` };
    },
    upload: async (typeId, file) => {
      const t = TYPES[typeId];
      if (!t) throw new ApiError(400, 'Fix the highlighted fields and try again.', { typeId: ['Choose an asset type.'] });
      if (file.size > IMPORT_MAX_BYTES) throw new ApiError(400, 'Fix the highlighted fields and try again.', { file: ['The file is larger than 10 MB. Split it into smaller files.'] });
      if (!/\.csv$/i.test(file.name)) throw new ApiError(400, 'Fix the highlighted fields and try again.', { file: ['The demo reads CSV files only. Save the sheet as CSV and try again.'] });
      const [header = [], ...lines] = parseCsv(await readText(file));
      const columns = header.map((h) => h.trim().toLowerCase());
      if (!columns.includes('name')) throw new ApiError(400, 'Fix the highlighted fields and try again.', { file: ['The first row must hold the column names, including name. Download the template to start from.'] });
      if (lines.length > IMPORT_MAX_ROWS) throw new ApiError(400, 'Fix the highlighted fields and try again.', { file: [`The file has more than ${IMPORT_MAX_ROWS.toLocaleString('en-US')} rows. Split it into smaller files.`] });
      const rows: ImportRow[] = lines.map((cells, n) => {
        const values = Object.fromEntries(columns.map((c, i) => [c, (cells[i] ?? '').trim()]));
        const errors: Record<string, string> = {};
        if (!values.name) errors.name = 'Give each asset a name.';
        if (values.status && !t.statuses.includes(values.status)) errors.status = `"${values.status}" isn't a status of ${t.name}. Use one of ${t.statuses.join(', ')}.`;
        if (values.site && !SITES.includes(values.site.toUpperCase())) errors.site = `No site has the code ${values.site}. Use one of ${SITES.join(', ')}.`;
        if (values.capacity_kw && Number.isNaN(Number(values.capacity_kw))) errors.capacity_kw = 'Enter a number, e.g. 350.';
        if (values.installed_on && !/^\d{4}-\d{2}-\d{2}$/.test(values.installed_on)) errors.installed_on = 'Use a date like 2024-03-31.';
        return { line: n + 2, values, errors };
      });
      const invalid = rows.filter((r) => Object.keys(r.errors).length).length;
      const i: AssetImport = {
        id: `imp${++seq}`, typeId, typeName: t.name, fileName: file.name, status: 'preview', columns, unknown: columns.filter((c) => !t.columns.includes(c)),
        rows, valid: rows.length - invalid, invalid, created: 0, createdAt: now().toISOString(), committedAt: null,
        cannotCommitReason: rows.length === 0 ? 'The file has no rows under the header.' : invalid ? `Fix the ${invalid} ${invalid === 1 ? 'row' : 'rows'} with errors in your file, then upload it again. Nothing is created until every row is valid.` : null,
      };
      imports.set(i.id, i);
      return out(i);
    },
    get: async (id) => {
      const i = imports.get(id);
      if (!i) throw new ApiError(404, 'No import has this id.');
      return out(i);
    },
    commit: async (id) => {
      const i = imports.get(id);
      if (!i) throw new ApiError(404, 'No import has this id.');
      if (i.status === 'committed') throw new ApiError(409, 'This import was already committed.');
      if (i.cannotCommitReason) throw new ApiError(409, i.cannotCommitReason);
      Object.assign(i, { status: 'committed', created: i.valid, committedAt: now().toISOString(), cannotCommitReason: 'This import was already committed.' });
      return out(i);
    },
  };
}
