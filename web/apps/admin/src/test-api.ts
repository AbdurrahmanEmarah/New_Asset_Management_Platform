import { vi } from 'vitest';
import type { Template } from '../../../shared/catalog/types';
import type { PlatformCatalogApi, TemplateInput } from './api/catalog';
import type { StartedSupportPass, SupportApi, SupportPass } from './api/support';
import { ApiError } from '../../../shared/api/http';
import type { Announcement, Client, DeadLetter, Invoice, Me, Plan, PlatformHealth, TenancyApi } from './api/tenancy';

export const OWNER: Me = { id: 'o1', name: 'Platform Owner', email: 'owner@inventra.local', roles: ['platform-owner'], canManageClients: true, canManageBilling: true, canOperate: true };
export const SUPPORT: Me = { id: 's1', name: 'Support Agent', email: 'support@inventra.local', roles: ['platform-support'], canManageClients: false, canManageBilling: false, canOperate: true };
export const BILLING: Me = { id: 'b1', name: 'Billing Clerk', email: 'billing@inventra.local', roles: ['platform-billing'], canManageClients: false, canManageBilling: true, canOperate: false };

export const PLANS: Plan[] = [
  { key: 'trial', name: 'Trial', maxUsers: 10, maxAssets: 500, storageGb: 5, modules: ['assets', 'maintenance'], isTrial: true },
  { key: 'starter', name: 'Starter', maxUsers: 25, maxAssets: 2000, storageGb: 20, modules: ['assets', 'maintenance'], isTrial: false },
  { key: 'business', name: 'Business', maxUsers: 200, maxAssets: 10000, storageGb: 100, modules: ['assets', 'maintenance', 'inventory', 'integrations'], isTrial: false },
];

export function client(overrides: Partial<Client> = {}): Client {
  return {
    id: 'c1', name: 'Gulf Facilities Co.', slug: 'gulf-fm', region: 'uae-north', regionName: 'UAE North',
    plan: { key: 'business', name: 'Business' }, status: 'active', ownerName: 'Mona Haddad', ownerEmail: 'mona@gulf-fm.example',
    createdAt: '2026-11-24T09:00:00Z', trialEndsAt: null, suspendedReason: null,
    usage: { users: { used: 171, limit: 200, state: 'warn' }, assets: { used: 8412, limit: 10000, state: 'warn' }, storageMb: { used: 0, limit: 102400, state: 'ok' } },
    ...overrides,
  };
}

export function fakeApi(overrides: Partial<TenancyApi> = {}): TenancyApi {
  return {
    me: vi.fn().mockResolvedValue(OWNER),
    listClients: vi.fn().mockResolvedValue([client()]),
    summary: vi.fn().mockResolvedValue({ active: 1, trial: 0, suspended: 0, nearLimit: 1, seatsInUse: 171 }),
    createClient: vi.fn(),
    suspend: vi.fn(),
    reactivate: vi.fn(),
    changePlan: vi.fn(),
    plans: vi.fn().mockResolvedValue(PLANS),
    regions: vi.fn().mockResolvedValue([{ key: 'uae-north', name: 'UAE North' }, { key: 'west-europe', name: 'West Europe' }]),
    audit: vi.fn().mockResolvedValue([]),
    ...fakePlatform(),
    ...overrides,
  };
}


export function pass(overrides: Partial<SupportPass> = {}): SupportPass {
  return {
    id: 'p1', clientId: 'c1', requestedByName: 'Support Agent', reason: 'Ticket #4182: imported assets are missing their location.',
    access: 'read', status: 'active', startedAt: '2026-11-24T09:00:00Z', expiresAt: '2026-11-24T10:00:00Z', endedAt: null, endedByName: null, actionCount: 2,
    ...overrides,
  };
}

export function started(overrides: Partial<SupportPass> = {}): StartedSupportPass {
  return { pass: pass(overrides), headerName: 'X-Support-Pass', headerValue: 'secret' };
}

export function fakeSupport(overrides: Partial<SupportApi> = {}): SupportApi {
  return {
    passes: vi.fn().mockResolvedValue([pass(), pass({ id: 'p0', status: 'expired', reason: 'Ticket #4011: roles help', endedAt: '2026-11-10T09:30:00Z' })]),
    start: vi.fn(),
    end: vi.fn(),
    ownerInvitation: vi.fn().mockResolvedValue({ clientId: 'c1', email: 'mona@gulf-fm.example', name: 'Mona Haddad', status: 'invited', expiresAt: '2026-12-01T09:00:00Z', acceptUrl: null }),
    reissueOwnerInvitation: vi.fn().mockResolvedValue({ clientId: 'c1', email: 'mona@gulf-fm.example', name: 'Mona Haddad', status: 'invited', expiresAt: '2026-12-01T09:00:00Z', acceptUrl: 'http://localhost:5174/join#abc' }),
    ...overrides,
  };
}

export const TEMPLATE: Template = {
  key: 'fire', name: 'Fire safety equipment', description: 'Extinguishers, pumps and valves.', category: 'Safety', tagPrefix: 'FS', iconKey: 'fire',
  fields: [{ key: 'zone', label: 'Zone', kind: 'choice', required: true, order: 0, rules: { options: ['Zone A', 'Zone B'] } }],
  statuses: [{ key: 'compliant', label: 'Compliant', meaning: 'ok', order: 0 }],
  updatedAt: '2026-10-01T09:00:00Z',
};

export function fakeCatalog(overrides: Partial<PlatformCatalogApi> = {}): PlatformCatalogApi {
  return {
    templates: vi.fn().mockResolvedValue([TEMPLATE]),
    saveTemplate: vi.fn().mockImplementation((key: string, body: TemplateInput) => Promise.resolve({
      ...body, key, updatedAt: '2026-11-25T09:00:00Z',
      fields: body.fields.map((f, i) => ({ ...f, key: f.key ?? f.label.toLowerCase(), order: i })),
      statuses: body.statuses.map((s, i) => ({ ...s, key: s.key ?? s.label.toLowerCase(), order: i })),
    })),
    deleteTemplate: vi.fn().mockResolvedValue(undefined),
    ...overrides,
  };
}

const HEALTH: PlatformHealth = {
  checkedAt: '2026-12-01T09:00:00Z', status: 'degraded', deadLetters: 3,
  services: [
    { service: 'access', status: 'healthy', detail: null, deadLetters: 0, responseMs: 12 },
    { service: 'inventory', status: 'degraded', detail: 'Database pool 9/10 in use', deadLetters: 2, responseMs: 240 },
    { service: 'search', status: 'unreachable', detail: 'No answer within 5 s', deadLetters: null, responseMs: 5000 },
    { service: 'workorders', status: 'healthy', detail: null, deadLetters: 1, responseMs: 18 },
  ],
};
const LETTERS: Record<string, DeadLetter[]> = {
  inventory: [
    { id: 'dl1', messageType: 'Inventra.Contracts.WorkOrderCompleted', exceptionType: 'Npgsql.PostgresException', exceptionMessage: '23505: duplicate key value violates unique constraint', source: 'workorders', receivedAt: '2026-11-30T10:00:00Z', failedAt: '2026-11-30T10:00:05Z', replayCount: 0, queuedForReplay: false },
    { id: 'dl2', messageType: 'Inventra.Contracts.AssetChanged', exceptionType: 'System.TimeoutException', exceptionMessage: 'The operation has timed out.', source: 'assets', receivedAt: '2026-11-29T08:00:00Z', failedAt: '2026-11-29T08:00:30Z', replayCount: 1, queuedForReplay: true },
  ],
  workorders: [
    { id: 'dl3', messageType: 'Inventra.Contracts.PartsIssued', exceptionType: null, exceptionMessage: null, source: 'inventory', receivedAt: null, failedAt: '2026-11-28T08:00:00Z', replayCount: 0, queuedForReplay: false },
  ],
};
const ANNOUNCEMENTS: Announcement[] = [
  { id: 'an1', title: 'Planned maintenance on Saturday', message: 'Inventra is read-only from 02:00 to 03:00 UTC.', level: 'warn', clients: [], startsAt: '2026-12-05T00:00:00Z', endsAt: '2026-12-06T04:00:00Z', state: 'scheduled', createdAt: '2026-11-30T09:00:00Z', createdByName: 'Platform Owner', updatedAt: null, updatedByName: null },
  { id: 'an2', title: 'New: reports and exports', message: 'Reports are now in the top menu.', level: 'info', clients: [{ id: 'c1', name: 'Gulf Facilities Co.' }], startsAt: '2026-11-30T00:00:00Z', endsAt: null, state: 'live', createdAt: '2026-11-30T08:00:00Z', createdByName: 'Platform Owner', updatedAt: null, updatedByName: null },
  { id: 'an3', title: 'Holiday support hours', message: 'Support answers within one working day.', level: 'info', clients: [], startsAt: '2026-11-01T00:00:00Z', endsAt: '2026-11-05T00:00:00Z', state: 'ended', createdAt: '2026-10-30T08:00:00Z', createdByName: 'Platform Owner', updatedAt: null, updatedByName: null },
];
const INVOICES: Invoice[] = [
  { id: 'i1', clientId: 'c1', clientName: 'Gulf Facilities Co.', number: 'INV-2026-011', periodStart: '2026-11-01', periodEnd: '2026-11-30', amount: 4500, currency: 'AED', dueOn: '2026-12-15', note: null, status: 'draft', overdue: false, createdAt: '2026-12-01T08:00:00Z', createdByName: 'Platform Owner', sentAt: null, paidAt: null, paymentReference: null },
  { id: 'i2', clientId: 'c1', clientName: 'Gulf Facilities Co.', number: 'INV-2026-010', periodStart: '2026-10-01', periodEnd: '2026-10-31', amount: 4500, currency: 'AED', dueOn: '2026-11-15', note: null, status: 'sent', overdue: true, createdAt: '2026-11-01T08:00:00Z', createdByName: 'Platform Owner', sentAt: '2026-11-01T09:00:00Z', paidAt: null, paymentReference: null },
  { id: 'i3', clientId: 'c1', clientName: 'Gulf Facilities Co.', number: 'INV-2026-009', periodStart: '2026-09-01', periodEnd: '2026-09-30', amount: 1234.5, currency: 'USD', dueOn: '2026-10-15', note: 'Pro-rated', status: 'paid', overdue: false, createdAt: '2026-10-01T08:00:00Z', createdByName: 'Platform Owner', sentAt: '2026-10-01T09:00:00Z', paidAt: '2026-10-10T00:00:00Z', paymentReference: 'TT-55120' },
];

/** In-memory health, dead letters, announcements and invoices, with the server's sentences. */
export function fakePlatform(): Pick<TenancyApi, 'health' | 'deadLetters' | 'replayDeadLetter' | 'discardDeadLetter' | 'announcements' | 'createAnnouncement' | 'updateAnnouncement' | 'deleteAnnouncement' | 'invoices' | 'createInvoice' | 'updateInvoice' | 'deleteInvoice' | 'sendInvoice' | 'markInvoicePaid'> {
  const letters = structuredClone(LETTERS);
  const notes = structuredClone(ANNOUNCEMENTS);
  const bills = structuredClone(INVOICES);
  let seq = 10;
  const letter = (service: string, id: string) => {
    if (!letters[service]) throw new ApiError(404, `No service is called ${service}.`);
    const l = letters[service]!.find((x) => x.id === id);
    if (!l) throw new ApiError(404, 'That message is no longer in the dead-letter queue.');
    return l;
  };
  const note = (id: string) => notes.find((x) => x.id === id) ?? (() => { throw new ApiError(404, 'No announcement has this id.'); })();
  const bill = (id: string) => bills.find((x) => x.id === id) ?? (() => { throw new ApiError(404, 'No invoice has this id.'); })();
  const clientRefs = (ids: string[]) => ids.map((id) => ({ id, name: id === 'c1' ? 'Gulf Facilities Co.' : id }));
  return {
    health: vi.fn(async () => structuredClone(HEALTH)),
    deadLetters: vi.fn(async (service: string) => {
      if (service === 'search') throw new ApiError(502, "The search service didn't answer, so its dead letters can't be listed. Check that it's running.");
      const items = letters[service] ?? [];
      return { service, total: items.length, items: structuredClone(items) };
    }),
    replayDeadLetter: vi.fn(async (service: string, id: string) => {
      const l = letter(service, id);
      if (l.queuedForReplay) throw new ApiError(409, 'This message is already queued to run again.');
      l.queuedForReplay = true;
      l.replayCount += 1;
      return { id, messageType: l.messageType };
    }),
    discardDeadLetter: vi.fn(async (service: string, id: string) => {
      const l = letter(service, id);
      letters[service] = letters[service]!.filter((x) => x.id !== id);
      return { id, messageType: l.messageType };
    }),
    announcements: vi.fn(async () => structuredClone(notes)),
    createAnnouncement: vi.fn(async (body) => {
      if (!body.title.trim()) throw new ApiError(400, 'Fix the highlighted fields and try again.', { title: ['Give the announcement a title.'] });
      const a: Announcement = { id: `an${++seq}`, title: body.title, message: body.message, level: body.level, clients: clientRefs(body.clientIds), startsAt: body.startsAt, endsAt: body.endsAt,
        state: body.startsAt > '2026-12-01T09:00:00Z' ? 'scheduled' : 'live', createdAt: '2026-12-01T09:00:00Z', createdByName: 'Platform Owner', updatedAt: null, updatedByName: null };
      notes.unshift(a);
      return structuredClone(a);
    }),
    updateAnnouncement: vi.fn(async (id: string, body) => {
      const a = note(id);
      if (a.state === 'ended') throw new ApiError(409, 'This announcement has ended, so it can\'t be changed. Create a new one instead.');
      Object.assign(a, { title: body.title, message: body.message, level: body.level, clients: clientRefs(body.clientIds), startsAt: body.startsAt, endsAt: body.endsAt, updatedAt: '2026-12-01T09:00:00Z', updatedByName: 'Platform Owner' });
      return structuredClone(a);
    }),
    deleteAnnouncement: vi.fn(async (id: string) => { note(id); notes.splice(notes.findIndex((x) => x.id === id), 1); }),
    invoices: vi.fn(async (clientId: string | null, status: string | null) => structuredClone(bills.filter((b) => (!clientId || b.clientId === clientId) && (!status || (status === 'overdue' ? b.overdue : b.status === status))))),
    createInvoice: vi.fn(async (body) => {
      if (bills.some((b) => b.number === body.number)) throw new ApiError(400, 'Fix the highlighted fields and try again.', { number: [`${body.number} is already used by another invoice.`] });
      const b: Invoice = { ...body, id: `i${++seq}`, clientName: 'Gulf Facilities Co.', status: 'draft', overdue: false, createdAt: '2026-12-01T09:00:00Z', createdByName: 'Platform Owner', sentAt: null, paidAt: null, paymentReference: null };
      bills.unshift(b);
      return structuredClone(b);
    }),
    updateInvoice: vi.fn(async (id: string, body) => {
      const b = bill(id);
      if (b.status !== 'draft') throw new ApiError(409, `Invoice ${b.number} has been sent, so it can't be changed. If it's wrong, enter a new invoice that corrects it.`);
      Object.assign(b, body);
      return structuredClone(b);
    }),
    deleteInvoice: vi.fn(async (id: string) => {
      const b = bill(id);
      if (b.status !== 'draft') throw new ApiError(409, `Invoice ${b.number} has been sent, so it stays on record. Enter a new invoice that corrects it instead.`);
      bills.splice(bills.indexOf(b), 1);
    }),
    sendInvoice: vi.fn(async (id: string) => {
      const b = bill(id);
      if (b.status !== 'draft') throw new ApiError(409, `Invoice ${b.number} is already marked as sent.`);
      Object.assign(b, { status: 'sent', sentAt: '2026-12-01T09:00:00Z' });
      return structuredClone(b);
    }),
    markInvoicePaid: vi.fn(async (id: string, paidAt: string, reference: string | null) => {
      const b = bill(id);
      if (b.status === 'draft') throw new ApiError(409, `Invoice ${b.number} is still a draft. Mark it as sent first.`);
      Object.assign(b, { status: 'paid', overdue: false, paidAt, paymentReference: reference });
      return structuredClone(b);
    }),
  };
}
