import { createHttp, type TokenSource } from '../../../../shared/api/http';
import type { UsageState } from '../../../../shared/ui';

export type ClientStatus = 'trial' | 'active' | 'payment_due' | 'suspended' | 'closed';
export type ClientFilter = 'all' | 'active' | 'attention' | 'suspended';

export interface UsageLine { used: number; limit: number; state: UsageState }

export interface Client {
  id: string;
  name: string;
  slug: string;
  region: string;
  regionName: string;
  plan: { key: string; name: string };
  status: ClientStatus;
  ownerName: string;
  ownerEmail: string;
  createdAt: string;
  trialEndsAt: string | null;
  suspendedReason: string | null;
  usage: { users: UsageLine; assets: UsageLine; storageMb: UsageLine };
}

export interface ClientSummary { active: number; trial: number; suspended: number; nearLimit: number; seatsInUse: number }
export interface Plan { key: string; name: string; maxUsers: number; maxAssets: number; storageGb: number; modules: string[]; isTrial: boolean }
export interface Region { key: string; name: string }
export interface AuditEntry { id: number; at: string; actorName: string; action: string; clientId: string | null; clientName: string | null; details: string }
export interface Me {
  id: string; name: string; email: string | null; roles: string[]; canManageClients: boolean; canManageBilling: boolean;
  /** Owner or Support: health, dead letters. */
  canOperate?: boolean;
}

// ---- Health and dead letters ----
export type HealthStatus = 'healthy' | 'degraded' | 'unhealthy' | 'unreachable';
export interface ServiceHealth { service: string; status: HealthStatus | string; detail: string | null; deadLetters: number | null; responseMs: number }
export interface PlatformHealth { checkedAt: string; status: HealthStatus | string; deadLetters: number; services: ServiceHealth[] }
export interface DeadLetter {
  id: string; messageType: string; exceptionType: string | null; exceptionMessage: string | null; source: string | null;
  receivedAt: string | null; failedAt: string | null; replayCount: number; queuedForReplay: boolean;
}
export interface DeadLetterList { service: string; total: number; items: DeadLetter[] }

// ---- Announcements ----
export type AnnouncementLevel = 'info' | 'warn';
export type AnnouncementState = 'scheduled' | 'live' | 'ended';
export interface Announcement {
  id: string; title: string; message: string; level: AnnouncementLevel | string;
  /** Empty means every client. */
  clients: { id: string; name: string }[];
  startsAt: string; endsAt: string | null; state: AnnouncementState | string;
  createdAt: string; createdByName: string; updatedAt: string | null; updatedByName: string | null;
}
export interface AnnouncementInput { title: string; message: string; level: AnnouncementLevel; clientIds: string[]; startsAt: string; endsAt: string | null }

// ---- Invoices ----
export type InvoiceStatus = 'draft' | 'sent' | 'paid';
export type InvoiceFilter = InvoiceStatus | 'overdue';
export interface Invoice {
  id: string; clientId: string; clientName: string; number: string; periodStart: string; periodEnd: string; amount: number; currency: string;
  dueOn: string | null; note: string | null; status: InvoiceStatus | string; overdue: boolean;
  createdAt: string; createdByName: string; sentAt: string | null; paidAt: string | null; paymentReference: string | null;
}
export interface InvoiceInput { clientId: string; number: string; periodStart: string; periodEnd: string; amount: number; currency: string; dueOn: string | null; note: string | null }

export interface NewClient { name: string; slug: string; region: string; planKey: string; ownerName: string; ownerEmail: string }

export interface TenancyApi {
  me(): Promise<Me>;
  listClients(filter: ClientFilter, search: string): Promise<Client[]>;
  summary(): Promise<ClientSummary>;
  createClient(body: NewClient): Promise<Client>;
  suspend(id: string, reason: string): Promise<Client>;
  reactivate(id: string): Promise<Client>;
  changePlan(id: string, planKey: string): Promise<Client>;
  plans(): Promise<Plan[]>;
  regions(): Promise<Region[]>;
  audit(clientId?: string): Promise<AuditEntry[]>;
  health(): Promise<PlatformHealth>;
  deadLetters(service: string, limit?: number): Promise<DeadLetterList>;
  replayDeadLetter(service: string, id: string): Promise<{ id: string; messageType: string }>;
  discardDeadLetter(service: string, id: string): Promise<{ id: string; messageType: string }>;
  announcements(): Promise<Announcement[]>;
  createAnnouncement(body: AnnouncementInput): Promise<Announcement>;
  updateAnnouncement(id: string, body: AnnouncementInput): Promise<Announcement>;
  deleteAnnouncement(id: string): Promise<void>;
  invoices(clientId: string | null, status: InvoiceFilter | null): Promise<Invoice[]>;
  createInvoice(body: InvoiceInput): Promise<Invoice>;
  updateInvoice(id: string, body: InvoiceInput): Promise<Invoice>;
  deleteInvoice(id: string): Promise<void>;
  sendInvoice(id: string): Promise<Invoice>;
  markInvoicePaid(id: string, paidAt: string, reference: string | null): Promise<Invoice>;
}

export function createTenancyApi(gatewayUrl: string, getToken: TokenSource): TenancyApi {
  const request = createHttp(`${gatewayUrl.replace(/\/$/, '')}/api/tenancy`, getToken);
  const post = <T,>(path: string, body?: unknown) =>
    request<T>(path, { method: 'POST', body: body === undefined ? undefined : JSON.stringify(body) });

  const send = <T,>(method: string, path: string, body?: unknown) =>
    request<T>(path, { method, body: body === undefined ? undefined : JSON.stringify(body) });
  const svc = (service: string) => `/platform/services/${encodeURIComponent(service)}/dead-letters`;
  return {
    health: () => request('/platform/health'),
    deadLetters: (service, limit = 100) => request(`${svc(service)}?limit=${limit}`),
    replayDeadLetter: (service, id) => send('POST', `${svc(service)}/${id}/replay`),
    discardDeadLetter: (service, id) => send('DELETE', `${svc(service)}/${id}`),
    announcements: () => request('/announcements'),
    createAnnouncement: (body) => send('POST', '/announcements', body),
    updateAnnouncement: (id, body) => send('PUT', `/announcements/${id}`, body),
    deleteAnnouncement: (id) => send('DELETE', `/announcements/${id}`),
    invoices: (clientId, status) => {
      const p = new URLSearchParams();
      if (clientId) p.set('clientId', clientId);
      if (status) p.set('status', status);
      const q = p.toString();
      return request(`/invoices${q ? `?${q}` : ''}`);
    },
    createInvoice: (body) => send('POST', '/invoices', body),
    updateInvoice: (id, body) => send('PUT', `/invoices/${id}`, body),
    deleteInvoice: (id) => send('DELETE', `/invoices/${id}`),
    sendInvoice: (id) => send('POST', `/invoices/${id}/send`),
    markInvoicePaid: (id, paidAt, reference) => send('POST', `/invoices/${id}/mark-paid`, { paidAt, reference }),
    me: () => request('/me'),
    listClients: (filter, search) => {
      const params = new URLSearchParams();
      if (filter !== 'all') params.set('status', filter);
      if (search.trim()) params.set('search', search.trim());
      const qs = params.toString();
      return request(`/clients${qs ? `?${qs}` : ''}`);
    },
    summary: () => request('/clients/summary'),
    createClient: (body) => post('/clients', body),
    suspend: (id, reason) => post(`/clients/${id}/suspend`, { reason }),
    reactivate: (id) => post(`/clients/${id}/reactivate`),
    changePlan: (id, planKey) => request(`/clients/${id}/plan`, { method: 'PUT', body: JSON.stringify({ planKey }) }),
    plans: () => request('/plans'),
    regions: () => request('/regions'),
    audit: (clientId) => request(`/audit${clientId ? `?clientId=${clientId}` : ''}`),
  };
}

export const STATUS_LABELS: Record<ClientStatus, { label: string; kind: 'ok' | 'warn' | 'fault' | 'info' | 'none' }> = {
  active: { label: 'Active', kind: 'ok' },
  trial: { label: 'Trial', kind: 'info' },
  payment_due: { label: 'Payment due', kind: 'warn' },
  suspended: { label: 'Suspended', kind: 'fault' },
  closed: { label: 'Closed', kind: 'none' },
};
