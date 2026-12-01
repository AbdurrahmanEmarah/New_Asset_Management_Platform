import { useId, useState, type FormEvent } from 'react';
import { ApiError } from '../../../../shared/api/http';
import { errorText } from '../../../../shared/errors';
import { useLoad } from '../../../../shared/hooks';
import { THEME_MODES, type ThemeMode } from '../../../../shared/theme/theme';
import { Button, Dialog, Field, Notice } from '../../../../shared/ui';
import { LOGO_MAX_BYTES, LOGO_TYPES, formatBytes } from '../api/assets';
import { useApi, useAssetApis } from '../api/context';
import { readOnlyReason, useMe, useRefreshMe } from '../me';

export const OWNER_ONLY_PROFILE = 'Only the Owner can change the company profile.';

/** Settings › Company profile: the name and logo people see in the top bar, and the default theme. */
export function CompanyProfilePage() {
  const me = useMe();
  const api = useApi();
  const refreshMe = useRefreshMe();
  const reason = readOnlyReason(me) ?? (me.isOwner ? null : OWNER_ONLY_PROFILE);
  const [branding, reload] = useLoad(() => api.branding(), [api]);
  const b = branding.data;
  const [saved, setSaved] = useState<string | null>(null);

  return (
    <div className="page">
      <div className="page-head">
        <div style={{ flexGrow: 1 }}>
          <div className="eyebrow">Settings · Company profile</div>
          <h1>Company profile</h1>
          <p className="muted" style={{ margin: '4px 0 0' }}>How your company appears to everyone in your workspace.</p>
        </div>
      </div>
      {saved ? <Notice kind="ok" action={<Button size="sm" onClick={() => setSaved(null)}>Dismiss</Button>}>{saved}</Notice> : null}
      {reason ? <Notice kind="info">{reason} You can see the profile, but not change it.</Notice> : null}
      {branding.status === 'error' && !b ? <Notice kind="error" action={<Button size="sm" onClick={reload}>Try again</Button>}>The company profile didn't load: {branding.error.message}</Notice> : null}
      {!b && branding.status === 'loading' ? <p className="muted" role="status">Loading the company profile…</p> : null}
      {b ? (
        <>
          <DetailsCard key={`${b.customDisplayName}|${b.defaultTheme}`} registeredName={me.company.name} customName={b.customDisplayName} defaultTheme={b.defaultTheme} reason={reason}
            onSaved={() => { setSaved('The company profile is saved.'); reload(); refreshMe(); }} />
          <LogoCard hasLogo={Boolean(b.logoUrl)} revision={b.logoRevision} reason={reason} onChanged={() => { reload(); refreshMe(); }} />
        </>
      ) : null}
    </div>
  );
}

function DetailsCard({ registeredName, customName, defaultTheme, reason, onSaved }: {
  registeredName: string; customName: string | null; defaultTheme: ThemeMode; reason: string | null; onSaved: () => void;
}) {
  const api = useApi();
  const [name, setName] = useState(customName ?? '');
  const [theme, setTheme] = useState<ThemeMode>(defaultTheme);
  const [errors, setErrors] = useState<{ displayName?: string; defaultTheme?: string }>({});
  const [message, setMessage] = useState<{ kind: 'ok' | 'error'; text: string } | null>(null);
  const [busy, setBusy] = useState(false);
  const changed = name.trim() !== (customName ?? '') || theme !== defaultTheme;

  async function submit(e: FormEvent) {
    e.preventDefault();
    if (name.trim().length > 80) return setErrors({ displayName: 'Use 80 characters or fewer.' });
    setBusy(true);
    setMessage(null);
    setErrors({});
    try {
      await api.updateBranding({ displayName: name.trim() || null, defaultTheme: theme });
      onSaved();
    } catch (err) {
      if (err instanceof ApiError && Object.keys(err.fieldErrors).length) setErrors({ displayName: err.field('displayName'), defaultTheme: err.field('defaultTheme') });
      else setMessage({ kind: 'error', text: errorText(err, 'The company profile could not be saved.') });
    } finally {
      setBusy(false);
    }
  }

  return (
    <section className="card" aria-labelledby="profile-details">
      <div className="toolbar"><h2 id="profile-details" className="card-title">Name and theme</h2></div>
      <form onSubmit={submit} noValidate className="stack-form">
        {message ? <Notice kind={message.kind}>{message.text}</Notice> : null}
        <Field label="Display name" error={errors.displayName} hint={`Shown in the top bar. Leave empty to use your registered name, ${registeredName}${registeredName.endsWith('.') ? '' : '.'}`}>
          <input className="input" value={name} placeholder={registeredName} disabled={Boolean(reason)} onChange={(e) => { setName(e.target.value); setErrors({}); }} />
        </Field>
        <Field label="Default theme" error={errors.defaultTheme} hint={'For people whose own appearance is set to "System". Anyone can still choose their own.'}>
          <select className="input" value={theme} disabled={Boolean(reason)} onChange={(e) => setTheme(e.target.value as ThemeMode)}>
            {THEME_MODES.map((m) => <option key={m.value} value={m.value}>{m.value === 'system' ? 'Follow each device' : m.label}</option>)}
          </select>
        </Field>
        <div>
          <Button type="submit" variant="primary" busy={busy} disabledReason={reason ?? (changed ? null : 'Nothing has changed yet.')}>{busy ? 'Saving…' : 'Save profile'}</Button>
        </div>
      </form>
    </section>
  );
}

function LogoCard({ hasLogo, revision, reason, onChanged }: { hasLogo: boolean; revision: number | null; reason: string | null; onChanged: () => void }) {
  const { documents } = useAssetApis();
  const [logo, reloadLogo] = useLoad(() => (hasLogo ? documents.logo() : Promise.resolve(null)), [documents, hasLogo, revision]);
  const [file, setFile] = useState<File | null>(null);
  const [preview, setPreview] = useState<string | null>(null);
  const [fileError, setFileError] = useState<string | null>(null);
  const [message, setMessage] = useState<{ kind: 'ok' | 'error'; text: string } | null>(null);
  const [busy, setBusy] = useState(false);
  const [removing, setRemoving] = useState(false);
  const inputId = useId();

  const choose = (f: File | null) => {
    if (preview && typeof URL.revokeObjectURL === 'function') URL.revokeObjectURL(preview);
    setMessage(null);
    setFile(f);
    const problem = !f ? null : !LOGO_TYPES.includes(f.type) ? 'Use a PNG, JPEG or WebP image.' : f.size > LOGO_MAX_BYTES ? `${f.name} is ${formatBytes(f.size)}; the logo must be 1 MB or smaller.` : null;
    setFileError(problem);
    setPreview(f && !problem && typeof URL.createObjectURL === 'function' ? URL.createObjectURL(f) : null);
  };
  const upload = async () => {
    if (!file) return;
    setBusy(true);
    setMessage(null);
    try {
      await documents.uploadLogo(file);
      choose(null);
      setMessage({ kind: 'ok', text: 'The new logo is in place. Everyone sees it the next time their page loads.' });
      onChanged();
      reloadLogo();
    } catch (err) {
      if (err instanceof ApiError && err.field('file')) setFileError(err.field('file') ?? null);
      else setMessage({ kind: 'error', text: errorText(err, 'The logo could not be uploaded.') });
    } finally {
      setBusy(false);
    }
  };

  return (
    <section className="card" aria-labelledby="profile-logo">
      <div className="toolbar"><h2 id="profile-logo" className="card-title">Logo</h2></div>
      <div className="stack-form">
        {message ? <Notice kind={message.kind}>{message.text}</Notice> : null}
        <div className="form-row" style={{ alignItems: 'center' }}>
          <div className="logo-preview" aria-label={preview ? 'Preview of the new logo' : 'Current logo'} role="img">
            {preview ? <img src={preview} alt="" /> : logo.data ? <img src={logo.data.url} alt="" /> : <span className="muted" style={{ fontSize: 13 }}>{logo.status === 'loading' && hasLogo ? 'Loading…' : 'No logo'}</span>}
          </div>
          <div style={{ display: 'flex', flexDirection: 'column', gap: 4, fontSize: 13 }} className="muted">
            {logo.data && !preview ? <span>{formatBytes(logo.data.sizeBytes)} · uploaded by {logo.data.uploadedByName}</span> : null}
            {preview ? <span>Preview of {file?.name}. Upload it to use it.</span> : null}
            {logo.status === 'error' && hasLogo ? <span className="field-error">The logo didn't load: {logo.error.message}</span> : null}
          </div>
        </div>
        <div className="field">
          <label htmlFor={inputId}>Choose an image</label>
          <input id={inputId} type="file" accept={LOGO_TYPES.join(',')} disabled={Boolean(reason)} aria-describedby={`${inputId}-hint`} onChange={(e) => choose(e.target.files?.[0] ?? null)} />
          <span id={`${inputId}-hint`} className="field-hint">PNG, JPEG or WebP, 1 MB or smaller. A wide logo on a transparent background works best.</span>
          {fileError ? <span className="field-error">{fileError}</span> : null}
        </div>
        <div className="row-actions" style={{ justifyContent: 'flex-start' }}>
          <Button variant="primary" busy={busy} disabledReason={reason ?? (!file ? 'Choose an image first.' : fileError)} onClick={() => void upload()}>{busy ? 'Uploading…' : 'Upload logo'}</Button>
          <Button disabledReason={reason ?? (hasLogo ? null : 'There is no logo to remove.')} onClick={() => setRemoving(true)}>Remove logo</Button>
        </div>
      </div>
      {removing ? (
        <RemoveDialog onClose={() => setRemoving(false)} run={async () => {
          await documents.removeLogo();
          setRemoving(false);
          setMessage({ kind: 'ok', text: 'The logo is removed. The top bar shows the Inventra mark again.' });
          onChanged();
        }} />
      ) : null}
    </section>
  );
}

function RemoveDialog({ onClose, run }: { onClose: () => void; run: () => Promise<void> }) {
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  return (
    <Dialog title="Remove the logo?" onClose={onClose}>
      <div className="stack-form" style={{ padding: 0 }}>
        {error ? <Notice kind="error">{error}</Notice> : null}
        <p style={{ margin: 0 }}>The top bar shows your company name with the Inventra mark instead.</p>
        <div className="dialog-actions">
          <Button onClick={onClose}>Cancel</Button>
          <Button variant="danger" busy={busy} onClick={() => {
            setBusy(true);
            setError(null);
            run().catch((err: unknown) => { setError(errorText(err, 'The logo could not be removed.')); setBusy(false); });
          }}>Remove logo</Button>
        </div>
      </div>
    </Dialog>
  );
}
