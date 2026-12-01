import { render } from '@testing-library/react';
import { ThemeProvider } from '../../../shared/theme/ThemeProvider';
import type { AccessApi } from './api/access';
import { createDemoAccessApi, type DemoOptions } from './api/demo';
import type { AssetApis } from './api/assets';
import { createDemoAssetApis, type DemoAssetOptions } from './api/demoAssets';
import { createDemoInventoryApi, workOrderInfo } from './api/demoInventory';
import { createDemoAnnouncementsApi } from './api/demoAnnouncements';
import { createDemoBranding } from './api/demoBranding';
import { createDemoImportsApi } from './api/demoImports';
import { createDemoIntegrationApi } from './api/demoIntegration';
import { createDemoNotificationsApi } from './api/demoNotifications';
import { createDemoReportsApi } from './api/demoReports';
import { createDemoSearchApi } from './api/demoSearch';
import { createDemoWorkOrdersApi, type DemoWorkOptions } from './api/demoWorkOrders';
import { Workspace } from './App';

/** Renders the signed-in workspace at a path, on the in-memory API (spied on, so calls can be checked). */
function spyAll<T extends object>(target: T): T {
  for (const key of Object.keys(target) as (keyof T)[]) {
    const fn = target[key];
    if (typeof fn === 'function' && !vi.isMockFunction(fn)) target[key] = vi.fn(fn as (...args: unknown[]) => unknown) as never;
  }
  return target;
}

export interface WorkspaceOptions extends DemoOptions {
  api?: Partial<AccessApi>;
  assets?: DemoAssetOptions & { catalog?: Partial<AssetApis['catalog']>; assets?: Partial<AssetApis['assets']>; documents?: Partial<AssetApis['documents']>; workorders?: Partial<AssetApis['workorders']>; work?: DemoWorkOptions; notifications?: Partial<AssetApis['notifications']>; noNotifications?: boolean; inventory?: Partial<AssetApis['inventory']>; search?: Partial<AssetApis['search']>; indexing?: boolean; reports?: Partial<AssetApis['reports']>; imports?: Partial<AssetApis['imports']>; integration?: Partial<AssetApis['integration']>; announcements?: Partial<AssetApis['announcements']>; noAnnouncements?: boolean };
}

export function renderWorkspace(path: string, options: WorkspaceOptions = {}) {
  const { api: overrides, assets: assetOptions = {}, ...demo } = options;
  const { catalog: catalogOverrides, assets: assetsOverrides, documents: documentsOverrides, workorders: workOverrides, work, notifications: notificationOverrides, noNotifications, inventory: inventoryOverrides, search: searchOverrides, indexing, reports: reportsOverrides, imports: importOverrides, integration: integrationOverrides, announcements: announcementOverrides, noAnnouncements, ...assetDemo } = assetOptions;
  const branding = demo.branding ?? createDemoBranding();
  const demoAssets = createDemoAssetApis({ now: () => new Date('2026-11-24T12:00:00Z'), branding, ...assetDemo });
  const workorders = spyAll({ ...createDemoWorkOrdersApi({ now: () => new Date('2026-11-29T12:00:00Z'), ...work }), ...workOverrides });
  const assetApis: AssetApis = {
    catalog: spyAll({ ...demoAssets.catalog, ...catalogOverrides }),
    assets: spyAll({ ...demoAssets.assets, ...assetsOverrides }),
    documents: spyAll({ ...demoAssets.documents, ...documentsOverrides }),
    notifications: spyAll({ ...createDemoNotificationsApi({ empty: noNotifications }), ...notificationOverrides }),
    workorders,
    search: spyAll({ ...createDemoSearchApi({ indexing }), ...searchOverrides }),
    reports: spyAll({ ...createDemoReportsApi(), ...reportsOverrides }),
    announcements: spyAll({ ...createDemoAnnouncementsApi({ none: noAnnouncements }), ...announcementOverrides }),
    imports: spyAll({ ...createDemoImportsApi({ now: () => new Date('2026-12-01T09:00:00Z') }), ...importOverrides }),
    integration: spyAll({ ...createDemoIntegrationApi({ now: () => new Date('2026-12-01T09:00:00Z') }), ...integrationOverrides }),
    inventory: spyAll({ ...createDemoInventoryApi({ now: () => new Date('2026-11-29T12:00:00Z'), workOrder: workOrderInfo(workorders) }), ...inventoryOverrides }),
  };
  const base = createDemoAccessApi({ now: () => new Date('2026-11-24T12:00:00Z'), ...demo, branding });
  const api = { ...base, ...overrides } as AccessApi;
  for (const key of Object.keys(api) as (keyof AccessApi)[]) {
    if (!vi.isMockFunction(api[key])) api[key] = vi.fn(api[key]) as never;
  }
  window.history.pushState(null, '', path);
  const onSignOut = vi.fn();
  render(<ThemeProvider><Workspace api={api} assetApis={assetApis} onSignOut={onSignOut} /></ThemeProvider>);
  return { api, onSignOut, ...assetApis };
}
