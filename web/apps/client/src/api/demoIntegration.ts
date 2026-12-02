/** In-memory API keys and webhooks shaped like the contract. Secrets are shown once, as the server does. */
import { ApiError } from '../../../../shared/api/http';
import type { ApiKey, Delivery, IntegrationApi, Webhook } from './integration';

const invalid = (errors: Record<string, string[]>) => new ApiError(400, 'Fix the highlighted fields and try again.', errors);
const ME = 'Mona Haddad';
const EVENTS = ['asset.created', 'asset.changed', 'asset.retired', 'workorder.status_changed', 'workorder.completed', 'stock.low',
  'purchase_request.drafted', 'purchase_request.submitted', 'purchase_request.approved', 'purchase_request.rejected', 'purchase_request.received'];
const SCOPES = [
  { key: 'assets.read', label: 'View assets' }, { key: 'assets.write', label: 'Add and edit assets' },
  { key: 'workorders.read', label: 'View work orders' }, { key: 'workorders.request', label: 'Raise work requests' },
  { key: 'inventory.read', label: 'View parts and stock' }, { key: 'inventory.manage', label: 'Manage parts, stores and stock' },
  { key: 'reports.view', label: 'View reports' },
];

const KEY_SEEDS: ApiKey[] = [
  { id: 'k1', name: 'ERP sync', hint: '…7f3a', scopes: ['assets.read', 'inventory.read', 'workorders.read'], siteIds: [], expiresAt: null, status: 'active',
    createdAt: '2026-10-02T09:00:00Z', createdByName: ME, rotatedAt: null, revokedAt: null, revokedByName: null, lastUsedAt: '2026-11-30T23:10:00Z' },
  { id: 'k2', name: 'Tower B BMS', hint: '…c41d', scopes: ['workorders.request'], siteIds: ['tower-b'], expiresAt: '2027-06-30T00:00:00Z', status: 'active',
    createdAt: '2026-11-10T09:00:00Z', createdByName: ME, rotatedAt: null, revokedAt: null, revokedByName: null, lastUsedAt: null },
  { id: 'k3', name: 'Old spreadsheet bot', hint: '…09be', scopes: ['assets.read'], siteIds: [], expiresAt: null, status: 'revoked',
    createdAt: '2026-06-01T09:00:00Z', createdByName: 'Omar Fathi', rotatedAt: null, revokedAt: '2026-09-01T09:00:00Z', revokedByName: ME, lastUsedAt: '2026-08-30T09:00:00Z' },
];
const HOOK_SEEDS: Webhook[] = [
  { id: 'w1', name: 'Purchasing system', url: 'https://erp.gulf-fm.example/hooks/inventra', events: ['purchase_request.*', 'stock.low'], active: true, disabledReason: null, consecutiveFailures: 0, createdAt: '2026-11-01T09:00:00Z', createdByName: ME },
  { id: 'w2', name: 'Teams channel', url: 'https://hooks.example.com/teams/maint', events: ['workorder.completed'], active: false,
    disabledReason: 'Turned off after 20 failed deliveries in a row (last: HTTP 410). Fix the receiver, then turn it back on.', consecutiveFailures: 20, createdAt: '2026-10-15T09:00:00Z', createdByName: 'Omar Fathi' },
];
const payload = (event: string, data: object) => JSON.stringify({ id: 'evt_1', type: event, occurredAt: '2026-11-30T10:00:00Z', data }, null, 2);
const DELIVERY_SEEDS: Record<string, Delivery[]> = {
  w1: [
    { id: 'd3', event: 'stock.low', status: 'failed', attempts: 6, lastStatusCode: 500, lastError: 'HTTP 500 Internal Server Error', createdAt: '2026-11-29T07:00:00Z', lastAttemptAt: '2026-11-29T13:00:00Z', deliveredAt: null, resendOf: null, payload: payload('stock.low', { partNumber: 'BLT-A42', store: 'HQ main store', available: 3, minLevel: 4 }) },
    { id: 'd2', event: 'purchase_request.approved', status: 'succeeded', attempts: 1, lastStatusCode: 200, lastError: null, createdAt: '2026-11-28T15:10:00Z', lastAttemptAt: '2026-11-28T15:10:01Z', deliveredAt: '2026-11-28T15:10:01Z', resendOf: null, payload: payload('purchase_request.approved', { number: 'PR-000003', total: 620 }) },
    { id: 'd1', event: 'purchase_request.submitted', status: 'pending', attempts: 2, lastStatusCode: null, lastError: 'Timed out after 10 s', createdAt: '2026-11-30T09:00:00Z', lastAttemptAt: '2026-11-30T09:05:00Z', deliveredAt: null, resendOf: null, payload: payload('purchase_request.submitted', { number: 'PR-000002' }) },
  ],
  w2: [],
};

export function createDemoIntegrationApi(options: { now?: () => Date } = {}): IntegrationApi {
  const now = options.now ?? (() => new Date());
  const keys: ApiKey[] = structuredClone(KEY_SEEDS);
  const hooks: Webhook[] = structuredClone(HOOK_SEEDS);
  const deliveries: Record<string, Delivery[]> = structuredClone(DELIVERY_SEEDS);
  let seq = 100;
  const secret = (prefix: string) => `${prefix}${'x'.repeat(8)}${(++seq).toString(36)}demo${seq}`;
  const key = (id: string) => {
    const k = keys.find((x) => x.id === id);
    if (!k) throw new ApiError(404, 'No API key has this id.');
    return k;
  };
  const hook = (id: string) => {
    const h = hooks.find((x) => x.id === id);
    if (!h) throw new ApiError(404, 'No webhook has this id.');
    return h;
  };
  const checkHook = (body: { name: string; url: string; events: string[] }) => {
    const errors: Record<string, string[]> = {};
    if (!body.name.trim()) errors.name = ['Give the webhook a name, e.g. "ERP".'];
    let url: URL | null = null;
    try { url = new URL(body.url); } catch { errors.url = ['Enter the full address, e.g. https://example.com/hooks/inventra.']; }
    if (url && url.protocol !== 'https:') errors.url = ['Use an https:// URL, so the events are encrypted on the way.'];
    if (!body.events.length) errors.events = ['Choose at least one event.'];
    if (Object.keys(errors).length) throw invalid(errors);
  };
  const deliver = (h: Webhook, event: string, resendOf: string | null, body: string): Delivery => {
    const d: Delivery = { id: `d${++seq}`, event, status: 'pending', attempts: 0, lastStatusCode: null, lastError: null, createdAt: now().toISOString(), lastAttemptAt: null, deliveredAt: null, resendOf, payload: body };
    (deliveries[h.id] ??= []).unshift(d);
    return structuredClone(d);
  };
  return {
    apiKeys: async () => structuredClone(keys),
    scopes: async () => structuredClone(SCOPES),
    createApiKey: async (body) => {
      const errors: Record<string, string[]> = {};
      if (!body.name.trim()) errors.name = ['Give the key a name that says what uses it, e.g. "ERP sync".'];
      if (!body.scopes.length) errors.scopes = ['Choose at least one permission.'];
      if (body.expiresAt && body.expiresAt <= now().toISOString()) errors.expiresAt = ['Choose a day in the future, or no expiry.'];
      if (Object.keys(errors).length) throw invalid(errors);
      const s = secret('ik_c1_');
      const k: ApiKey = { id: `k${++seq}`, name: body.name.trim(), hint: `…${s.slice(-4)}`, scopes: [...body.scopes].sort(), siteIds: body.siteIds, expiresAt: body.expiresAt, status: 'active',
        createdAt: now().toISOString(), createdByName: ME, rotatedAt: null, revokedAt: null, revokedByName: null, lastUsedAt: null };
      keys.unshift(k);
      return { apiKey: structuredClone(k), key: s };
    },
    rotateApiKey: async (id) => {
      const k = key(id);
      if (k.status !== 'active') throw new ApiError(409, `${k.name} is ${k.status}, so it can't be rotated. Create a new key instead.`);
      const s = secret('ik_c1_');
      Object.assign(k, { hint: `…${s.slice(-4)}`, rotatedAt: now().toISOString() });
      return { apiKey: structuredClone(k), key: s };
    },
    revokeApiKey: async (id) => {
      const k = key(id);
      if (k.status === 'revoked') throw new ApiError(409, `${k.name} is already revoked.`);
      Object.assign(k, { status: 'revoked', revokedAt: now().toISOString(), revokedByName: ME });
      return structuredClone(k);
    },
    events: async () => [...EVENTS],
    webhooks: async () => structuredClone(hooks),
    createWebhook: async (body) => {
      checkHook(body);
      const h: Webhook = { id: `w${++seq}`, name: body.name.trim(), url: body.url.trim(), events: body.events, active: body.active, disabledReason: null, consecutiveFailures: 0, createdAt: now().toISOString(), createdByName: ME };
      hooks.push(h);
      deliveries[h.id] = [];
      return { webhook: structuredClone(h), secret: secret('whsec_') };
    },
    updateWebhook: async (id, body) => {
      const h = hook(id);
      checkHook(body);
      Object.assign(h, { name: body.name.trim(), url: body.url.trim(), events: body.events, active: body.active }, body.active ? { disabledReason: null, consecutiveFailures: 0 } : {});
      return structuredClone(h);
    },
    deleteWebhook: async (id) => {
      hook(id);
      hooks.splice(hooks.findIndex((x) => x.id === id), 1);
    },
    rotateSecret: async (id) => ({ webhook: structuredClone(hook(id)), secret: secret('whsec_') }),
    deliveries: async (id, page, pageSize) => {
      hook(id);
      const rows = deliveries[id] ?? [];
      return { items: structuredClone(rows.slice((page - 1) * pageSize, page * pageSize)), total: rows.length, page, pageSize };
    },
    resend: async (id, deliveryId) => {
      const h = hook(id);
      if (!h.active) throw new ApiError(409, `${h.name} is turned off. Turn it on before you resend.`);
      const d = (deliveries[id] ?? []).find((x) => x.id === deliveryId);
      if (!d) throw new ApiError(404, 'No delivery has this id.');
      return deliver(h, d.event, d.id, d.payload);
    },
    ping: async (id) => {
      const h = hook(id);
      if (!h.active) throw new ApiError(409, `${h.name} is turned off. Turn it on before you send a ping.`);
      return deliver(h, 'ping', null, JSON.stringify({ type: 'ping', occurredAt: now().toISOString() }, null, 2));
    },
  };
}
