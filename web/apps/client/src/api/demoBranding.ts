/** Branding shared by the Access and Documents fakes, as the real services share it through events. */
import { ApiError } from '../../../../shared/api/http';
import type { ThemeMode } from '../../../../shared/theme/theme';
import type { Branding } from './access';
import { LOGO_MAX_BYTES, LOGO_TYPES, type Logo } from './assets';

export interface DemoBranding { customDisplayName: string | null; defaultTheme: ThemeMode; logo: Logo | null }

export function createDemoBranding(initial: Partial<DemoBranding> = {}): DemoBranding {
  return { customDisplayName: null, defaultTheme: 'system', logo: null, ...initial };
}

export function brandingOf(store: DemoBranding, companyName: string): Branding {
  return {
    displayName: store.customDisplayName ?? companyName, customDisplayName: store.customDisplayName, defaultTheme: store.defaultTheme,
    logoUrl: store.logo ? '/api/documents/branding/logo' : null, logoRevision: store.logo?.revision ?? null,
  };
}

/** A tiny square PNG in the action colour, so the demo shows a logo without a network. */
const DEMO_LOGO = 'data:image/svg+xml;utf8,' + encodeURIComponent('<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 32 32"><rect width="32" height="32" rx="6" fill="#145A46"/><text x="16" y="21" font-size="14" text-anchor="middle" fill="#fff" font-family="sans-serif">G</text></svg>');

export function demoLogoApi(store: DemoBranding, now: () => Date) {
  return {
    logo: async (): Promise<Logo> => {
      if (!store.logo) throw new ApiError(404, 'Your company has no logo yet.');
      return structuredClone(store.logo);
    },
    uploadLogo: async (file: File): Promise<Logo> => {
      if (!LOGO_TYPES.includes(file.type)) throw new ApiError(400, 'Fix the highlighted fields and try again.', { file: ['Use a PNG, JPEG or WebP image.'] });
      if (file.size > LOGO_MAX_BYTES) throw new ApiError(400, 'Fix the highlighted fields and try again.', { file: ['The logo must be 1 MB or smaller.'] });
      const url = typeof URL.createObjectURL === 'function' ? URL.createObjectURL(file) : DEMO_LOGO;
      store.logo = { url, expiresAt: new Date(now().getTime() + 5 * 60_000).toISOString(), contentType: file.type, sizeBytes: file.size, revision: (store.logo?.revision ?? 0) + 1, uploadedAt: now().toISOString(), uploadedByName: 'Mona Haddad' };
      return structuredClone(store.logo);
    },
    removeLogo: async (): Promise<void> => {
      if (!store.logo) throw new ApiError(404, 'Your company has no logo yet.');
      store.logo = null;
    },
  };
}

export { DEMO_LOGO };
