import { createContext, useContext, type ReactNode } from 'react';
import type { AccessMe } from './api/access';
import type { ThemeMode } from '../../../shared/theme/theme';

const MeContext = createContext<AccessMe | null>(null);
const RefreshContext = createContext<() => void>(() => {});

export function MeProvider({ me, refresh, children }: { me: AccessMe; refresh?: () => void; children: ReactNode }) {
  return (
    <MeContext.Provider value={me}>
      <RefreshContext.Provider value={refresh ?? noop}>{children}</RefreshContext.Provider>
    </MeContext.Provider>
  );
}

function noop() {}

/** Loads /me again, e.g. after the company profile changed, so the top bar shows the new name and logo. */
export function useRefreshMe(): () => void {
  return useContext(RefreshContext);
}

/** The theme to use: the person's own, or the company's default when theirs is "system". */
export function effectiveTheme(me: Pick<AccessMe, 'theme' | 'branding'>): ThemeMode {
  return me.theme === 'system' && me.branding ? me.branding.defaultTheme : me.theme;
}

export function useMe(): AccessMe {
  const me = useContext(MeContext);
  if (!me) throw new Error('useMe must be used inside <MeProvider>.');
  return me;
}

export function can(me: AccessMe, permission: string): boolean {
  return me.permissions.includes(permission);
}

/** The reason shown on a button the signed-in person isn't allowed to use, or null. */
export const READ_ONLY_PASS = 'Read-only support pass';

/** Set while platform support uses this workspace on a read-only pass: every change is refused. */
export function readOnlyReason(me: AccessMe): string | null {
  return me.supportSession?.access === 'read' ? READ_ONLY_PASS : null;
}

export function needs(me: AccessMe, permission: string, what: string): string | null {
  return readOnlyReason(me) ?? (can(me, permission) ? null : `You need the ${permission} permission to ${what}. Ask an Admin.`);
}

/**
 * The sites where the signed-in person holds a permission: 'all', or a list of site ids.
 * Site scope lives on each role assignment; the server checks again.
 */
export function sitesWith(me: AccessMe, permission: string): 'all' | string[] {
  const roles = me.roles.filter((r) => r.kind === 'owner' || r.permissions.includes(permission));
  if (roles.some((r) => r.allSites)) return 'all';
  return [...new Set(roles.flatMap((r) => r.siteIds))];
}

/** Whether a navigation item that needs `permission` is shown: no permission needed, held, or support staff on a pass. */
export function canSee(me: AccessMe, permission: string | undefined): boolean {
  return !permission || can(me, permission) || !!me.supportSession;
}

/** Like needs(), for reading or exporting: a read-only support pass may do it, as may anyone holding the permission. */
export function readReason(me: AccessMe, permission: string, what: string): string | null {
  return can(me, permission) || me.supportSession ? null : `You need the ${permission} permission to ${what}. Ask an Admin.`;
}
