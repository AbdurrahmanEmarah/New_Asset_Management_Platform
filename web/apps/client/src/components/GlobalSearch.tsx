import { useEffect, useId, useRef, useState, type KeyboardEvent } from 'react';
import { useNavigate } from 'react-router';
import { useDebounced, useLoad } from '../../../../shared/hooks';
import { Button, Notice } from '../../../../shared/ui';
import { useAssetApis } from '../api/context';
import { SEARCH_GROUPS, type SearchResult } from '../api/search';

const MIN = 2;

/** True when the key press came from somewhere a person is typing, where "/" must stay a character. */
function typing(target: EventTarget | null): boolean {
  const el = target as HTMLElement | null;
  return Boolean(el && (el.isContentEditable || ['INPUT', 'TEXTAREA', 'SELECT'].includes(el.tagName)));
}

/**
 * Search across assets, work orders and parts from the top bar. "/" or Ctrl+K (⌘K) focuses it;
 * arrow keys move through the results and Enter opens one.
 */
export function GlobalSearch() {
  const { search } = useAssetApis();
  const navigate = useNavigate();
  const [text, setText] = useState('');
  const [open, setOpen] = useState(false);
  const [active, setActive] = useState(0);
  const q = useDebounced(text.trim(), 250);
  const [result, reload] = useLoad(() => (q.length >= MIN ? search.search(q, 20) : Promise.resolve(null)), [search, q]);
  const inputRef = useRef<HTMLInputElement>(null);
  const boxRef = useRef<HTMLDivElement>(null);
  const listId = useId();
  const optionId = (i: number) => `${listId}-opt-${i}`;

  useEffect(() => {
    const onKey = (e: globalThis.KeyboardEvent) => {
      const ctrlK = (e.ctrlKey || e.metaKey) && e.key.toLowerCase() === 'k';
      if (ctrlK || (e.key === '/' && !typing(e.target) && !e.ctrlKey && !e.metaKey && !e.altKey)) {
        e.preventDefault();
        inputRef.current?.focus();
        inputRef.current?.select();
        setOpen(true);
      }
    };
    const onDown = (e: MouseEvent) => {
      if (!boxRef.current?.contains(e.target as Node)) setOpen(false);
    };
    document.addEventListener('keydown', onKey);
    document.addEventListener('mousedown', onDown);
    return () => {
      document.removeEventListener('keydown', onKey);
      document.removeEventListener('mousedown', onDown);
    };
  }, []);

  // Results in display order (grouped), so the arrow keys follow what's on screen.
  const items = result.data?.items ?? [];
  const groups = SEARCH_GROUPS.map((g) => ({ ...g, items: items.filter((r) => r.type === g.type) }))
    .concat([{ type: 'other' as never, label: 'Other', items: items.filter((r) => !SEARCH_GROUPS.some((g) => g.type === r.type)) }])
    .filter((g) => g.items.length)
    .map((g, i, all) => ({ ...g, start: all.slice(0, i).reduce((n, x) => n + x.items.length, 0) }));
  const ordered = groups.flatMap((g) => g.items);
  const current = Math.min(active, Math.max(0, ordered.length - 1));
  const fresh = result.status === 'ready' && q === text.trim();
  const showPanel = open && text.trim().length >= MIN;

  const go = (r: SearchResult) => {
    setOpen(false);
    setText('');
    inputRef.current?.blur();
    navigate(r.link);
  };

  const onKeyDown = (e: KeyboardEvent<HTMLInputElement>) => {
    if (e.key === 'ArrowDown' && ordered.length) {
      e.preventDefault();
      setOpen(true);
      setActive((current + 1) % ordered.length);
    } else if (e.key === 'ArrowUp' && ordered.length) {
      e.preventDefault();
      setActive((current - 1 + ordered.length) % ordered.length);
    } else if (e.key === 'Enter' && showPanel && ordered[current]) {
      e.preventDefault();
      go(ordered[current]);
    } else if (e.key === 'Escape') {
      if (open && text) setOpen(false);
      else inputRef.current?.blur();
    }
  };

  return (
    <div className="search" ref={boxRef}>
      <svg className="search-icon" width="16" height="16" viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth="2" strokeLinecap="round" aria-hidden="true">
        <circle cx="11" cy="11" r="7" /><path d="m20 20-3.5-3.5" />
      </svg>
      <input
        ref={inputRef}
        className="input search-input"
        type="search"
        role="combobox"
        aria-label="Search assets, work orders and parts"
        aria-expanded={showPanel}
        aria-controls={listId}
        aria-autocomplete="list"
        aria-activedescendant={showPanel && ordered.length ? optionId(current) : undefined}
        aria-keyshortcuts="/ Control+K"
        placeholder="Search"
        value={text}
        onChange={(e) => { setText(e.target.value); setActive(0); setOpen(true); }}
        onFocus={() => setOpen(true)}
        onKeyDown={onKeyDown}
      />
      <kbd className="search-key" aria-hidden="true">/</kbd>
      {showPanel ? (
        <div className="search-panel card">
          {result.data?.indexing ? <p className="search-note">Building the search index for your company… results may be incomplete.</p> : null}
          {result.status === 'error' ? (
            <div style={{ padding: 8 }}><Notice kind="error" action={<Button size="sm" onClick={reload}>Try again</Button>}>Search didn't work: {result.error.message}</Notice></div>
          ) : null}
          {!fresh && result.status !== 'error' ? <p className="muted search-note" role="status">Searching…</p> : null}
          {fresh && ordered.length === 0 ? <p className="muted search-empty" role="status">Nothing matches '{q}'.</p> : null}
          <div id={listId} role="listbox" aria-label="Search results" className="search-list">
            {groups.map((g) => (
              <div key={g.label} role="group" aria-label={g.label}>
                <div className="eyebrow search-group" aria-hidden="true">{g.label}</div>
                {g.items.map((r, j) => {
                  const i = g.start + j;
                  return (
                    <div key={`${r.type}:${r.id}`} id={optionId(i)} role="option" aria-selected={i === current}
                      className={`search-option${i === current ? ' search-option-on' : ''}`}
                      onMouseEnter={() => setActive(i)} onMouseDown={(e) => e.preventDefault()} onClick={() => go(r)}>
                      <span className="search-title">{r.title}</span>
                      <span className="search-sub muted">{[r.subtitle, r.siteName].filter(Boolean).join(' · ')}</span>
                    </div>
                  );
                })}
              </div>
            ))}
          </div>
        </div>
      ) : null}
    </div>
  );
}
