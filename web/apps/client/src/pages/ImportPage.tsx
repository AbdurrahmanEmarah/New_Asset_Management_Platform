import { useId, useState, type FormEvent } from 'react';
import { Link, useSearchParams } from 'react-router';
import { ApiError } from '../../../../shared/api/http';
import { errorText } from '../../../../shared/errors';
import { useLoad } from '../../../../shared/hooks';
import { Button, Notice, StatusPill } from '../../../../shared/ui';
import { formatBytes } from '../api/assets';
import { useAssetApis } from '../api/context';
import { IMPORT_MAX_BYTES, IMPORT_MAX_ROWS, type AssetImport, type ImportRow } from '../api/imports';
import { readOnlyReason, sitesWith, useMe } from '../me';
import { DownloadButtons } from './reports/ReportsPage';

const STEPS = ['Choose a type', 'Upload a file', 'Check the rows', 'Done'];

/** Errors not tied to a column the file has (the whole row, or a missing column). */
function rowErrors(row: ImportRow, columns: string[]): string[] {
  return Object.entries(row.errors).filter(([k]) => !columns.includes(k)).map(([, v]) => v);
}

/** Assets › Import: template, upload, preview with per-cell errors, commit. */
export function ImportPage() {
  const { catalog, imports } = useAssetApis();
  const me = useMe();
  const [params, setParams] = useSearchParams();
  const [types] = useLoad(() => catalog.types(false), [catalog]);
  const typeId = params.get('type') ?? '';
  const [file, setFile] = useState<File | null>(null);
  const [fileError, setFileError] = useState<string | null>(null);
  const [preview, setPreview] = useState<AssetImport | null>(null);
  const [busy, setBusy] = useState<'upload' | 'commit' | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [onlyErrors, setOnlyErrors] = useState(false);
  const fileId = useId();
  const writable = sitesWith(me, 'assets.write');
  const blocked = readOnlyReason(me) ?? (writable === 'all' || writable.length > 0 ? null : 'You need the assets.write permission at one or more sites to import assets. Ask an Admin.');
  const step = preview?.status === 'committed' ? 3 : preview ? 2 : typeId ? 1 : 0;
  const type = types.data?.find((t) => t.id === typeId);

  const chooseType = (id: string) => {
    setParams(id ? { type: id } : {}, { replace: true });
    setPreview(null);
    setError(null);
  };
  const chooseFile = (f: File | null) => {
    setFile(f);
    setError(null);
    setFileError(f && f.size > IMPORT_MAX_BYTES ? `${f.name} is ${formatBytes(f.size)}; the limit is 10 MB. Split it into smaller files.`
      : f && !/\.(csv|xlsx)$/i.test(f.name) ? 'Choose a .csv or .xlsx file.' : null);
  };
  const upload = async (e: FormEvent) => {
    e.preventDefault();
    if (!file || fileError) return;
    setBusy('upload');
    setError(null);
    try {
      setPreview(await imports.upload(typeId, file));
      setOnlyErrors(false);
    } catch (err) {
      if (err instanceof ApiError && (err.field('file') || err.field('typeId'))) setFileError(err.field('file') ?? err.field('typeId') ?? null);
      else setError(errorText(err, 'The file could not be read.'));
    } finally {
      setBusy(null);
    }
  };
  const commit = async () => {
    if (!preview) return;
    setBusy('commit');
    setError(null);
    try {
      setPreview(await imports.commit(preview.id));
    } catch (err) {
      setError(errorText(err, 'The import could not be committed.'));
    } finally {
      setBusy(null);
    }
  };
  const restart = () => {
    setPreview(null);
    setFile(null);
    setFileError(null);
    setError(null);
  };

  if (blocked) {
    return (
      <div className="page">
        <div className="eyebrow"><Link to="/assets">Assets</Link> · Import</div>
        <h1>Import assets</h1>
        <Notice kind="info">{blocked}</Notice>
      </div>
    );
  }

  const rows = preview ? (onlyErrors ? preview.rows.filter((r) => Object.keys(r.errors).length) : preview.rows) : [];
  const hasRowErrors = preview?.rows.some((r) => rowErrors(r, preview.columns).length) ?? false;

  return (
    <div className="page">
      <div className="page-head">
        <div style={{ flexGrow: 1 }}>
          <div className="eyebrow"><Link to="/assets">Assets</Link> · Import</div>
          <h1>Import assets</h1>
          <p className="muted" style={{ margin: '4px 0 0' }}>Add many assets of one type from a spreadsheet. Nothing is created until you've checked the rows.</p>
        </div>
      </div>
      <ol className="steps" aria-label="Import steps">
        {STEPS.map((s, i) => (
          <li key={s} className={i === step ? 'step-on' : i < step ? 'step-done' : undefined} aria-current={i === step ? 'step' : undefined}>
            <span className="step-num mono">{i + 1}</span> {s}
          </li>
        ))}
      </ol>
      {error ? <Notice kind="error" action={<Button size="sm" onClick={() => setError(null)}>Dismiss</Button>}>{error}</Notice> : null}

      {preview?.status !== 'committed' ? (
        <section className="card" aria-label="Type and file">
          <div className="stack-form">
            <div className="form-row" style={{ alignItems: 'flex-end' }}>
              <label className="field" style={{ flex: '1 1 240px' }}>
                <span>Asset type</span>
                <select className="input" value={typeId} disabled={Boolean(preview)} onChange={(e) => chooseType(e.target.value)}>
                  <option value="">{types.status === 'loading' ? 'Loading types…' : 'Choose a type'}</option>
                  {(types.data ?? []).filter((t) => !t.isArchived).map((t) => <option key={t.id} value={t.id}>{t.name}</option>)}
                </select>
              </label>
              <div className="field">
                <span>Template</span>
                <DownloadButtons what={`the ${type?.name ?? ''} import template`} label="Template"
                  disabledReason={typeId ? null : 'Choose an asset type first.'} run={(f) => imports.template(typeId, f)} />
              </div>
            </div>
            {types.status === 'error' ? <Notice kind="error">Asset types didn't load: {types.error.message}</Notice> : null}
            <p className="muted" style={{ margin: 0, fontSize: 13 }}>
              The template has one column per field of the type, plus name, status, site (its code), location and parent (a tag). Keep the first row as it is.
            </p>
            {!preview ? (
              <form onSubmit={upload} noValidate style={{ display: 'flex', flexDirection: 'column', gap: 8 }}>
                <div className="field">
                  <label htmlFor={fileId}>File</label>
                  <input id={fileId} type="file" accept=".csv,.xlsx,text/csv,application/vnd.openxmlformats-officedocument.spreadsheetml.sheet" disabled={!typeId}
                    aria-describedby={`${fileId}-hint`} onChange={(e) => chooseFile(e.target.files?.[0] ?? null)} />
                  <span id={`${fileId}-hint`} className="field-hint">CSV or XLSX, up to 10 MB and {IMPORT_MAX_ROWS.toLocaleString('en-US')} rows.{file ? ` ${file.name} · ${formatBytes(file.size)}` : ''}</span>
                  {fileError ? <span className="field-error">{fileError}</span> : null}
                </div>
                <div>
                  <Button type="submit" variant="primary" busy={busy === 'upload'}
                    disabledReason={!typeId ? 'Choose an asset type first.' : !file ? 'Choose a file to upload.' : fileError}>
                    {busy === 'upload' ? 'Reading the file…' : 'Upload and check'}
                  </Button>
                </div>
              </form>
            ) : null}
          </div>
        </section>
      ) : null}

      {preview && preview.status === 'preview' ? (
        <section className="card" aria-label="Preview">
          <div className="toolbar" style={{ justifyContent: 'space-between' }}>
            <div>
              <h2 className="card-title">{preview.fileName}</h2>
              <span className="muted" style={{ fontSize: 13 }} role="status">
                {preview.rows.length.toLocaleString('en-US')} rows: {preview.valid.toLocaleString('en-US')} ready, {preview.invalid.toLocaleString('en-US')} with errors
              </span>
            </div>
            <div className="row-actions">
              <Button onClick={restart}>Choose another file</Button>
              <Button variant="primary" busy={busy === 'commit'} disabledReason={preview.cannotCommitReason} onClick={() => void commit()}>
                {busy === 'commit' ? 'Creating…' : `Create ${preview.valid.toLocaleString('en-US')} ${preview.valid === 1 ? 'asset' : 'assets'}`}
              </Button>
            </div>
          </div>
          {preview.unknown.length ? (
            <div style={{ padding: '12px 16px 0' }}>
              <Notice kind="warn">These columns aren't fields of {preview.typeName} and will be ignored: {preview.unknown.join(', ')}. Check the spelling against the template.</Notice>
            </div>
          ) : null}
          <div className="toolbar">
            <label className="check-row" style={{ padding: 0, fontSize: 14 }}>
              <input type="checkbox" checked={onlyErrors} disabled={!preview.invalid} onChange={(e) => setOnlyErrors(e.target.checked)} />
              Show only rows with errors
            </label>
          </div>
          {rows.length === 0 ? <div className="empty"><strong>{preview.rows.length ? 'No rows have errors' : 'The file has no rows'}</strong></div> : (
            <div className="table-scroll">
              <table className="data import-table">
                <thead>
                  <tr>
                    <th>Line</th>
                    {hasRowErrors ? <th>Row</th> : null}
                    {preview.columns.map((c) => <th key={c} className={preview.unknown.includes(c) ? 'col-unknown' : undefined}>{c}{preview.unknown.includes(c) ? <span className="visually-hidden"> (ignored)</span> : null}</th>)}
                  </tr>
                </thead>
                <tbody>
                  {rows.map((r) => {
                    const whole = rowErrors(r, preview.columns);
                    return (
                      <tr key={r.line} className={Object.keys(r.errors).length ? 'row-invalid' : undefined}>
                        <td className="mono">{r.line}</td>
                        {hasRowErrors ? <td>{whole.map((m) => <div key={m} className="cell-error">{m}</div>)}</td> : null}
                        {preview.columns.map((c) => (
                          <td key={c} className={r.errors[c] ? 'cell-invalid' : preview.unknown.includes(c) ? 'col-unknown' : undefined}>
                            {r.values[c] || <span className="muted">—</span>}
                            {r.errors[c] ? <div className="cell-error">{r.errors[c]}</div> : null}
                          </td>
                        ))}
                      </tr>
                    );
                  })}
                </tbody>
              </table>
            </div>
          )}
          {preview.cannotCommitReason ? <p className="foot-note" style={{ color: 'var(--warn)' }}>{preview.cannotCommitReason}</p> : null}
        </section>
      ) : null}

      {preview?.status === 'committed' ? (
        <section className="card" aria-label="Import finished">
          <div className="empty">
            <StatusPill kind="ok">Imported</StatusPill>
            <strong>{preview.created.toLocaleString('en-US')} {preview.typeName} {preview.created === 1 ? 'asset was' : 'assets were'} added</strong>
            <span>From {preview.fileName}. Each one is in the audit log as created by you.</span>
            <div className="row-actions" style={{ justifyContent: 'center' }}>
              <Link className="btn btn-primary" to={`/assets?type=${preview.typeId}`}>View them in the register</Link>
              <Button onClick={restart}>Import another file</Button>
            </div>
          </div>
        </section>
      ) : null}
    </div>
  );
}
