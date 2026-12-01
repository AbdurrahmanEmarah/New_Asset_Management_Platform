/** API keys and webhooks (docs/contracts/integration.openapi.json). Gateway prefix /api/integration. */
import { createHttp, queryString, type TokenSource } from '../../../../shared/api/http';
import type { StatusKind } from '../../../../shared/ui';

export const INTEGRATIONS_MANAGE = 'integrations.manage';
export const API_KEY_RATE_PER_MINUTE = 600;

export type ApiKeyStatus = 'active' | 'revoked' | 'expired';
export interface ApiKey {
  id: string; name: string;
  /** The last characters, e.g. "…abcd". */
  hint: string;
  scopes: string[]; siteIds: string[]; expiresAt: string | null; status: ApiKeyStatus | string;
  createdAt: string; createdByName: string; rotatedAt: string | null; revokedAt: string | null; revokedByName: string | null; lastUsedAt: string | null;
}
/** The key text is only ever in this response; it can't be read again. */
export interface ApiKeySecret { apiKey: ApiKey; key: string }
export interface ScopeOption { key: string; label: string }
export interface ApiKeyInput { name: string; scopes: string[]; siteIds: string[]; expiresAt: string | null }

export interface Webhook { id: string; name: string; url: string; events: string[]; active: boolean; disabledReason: string | null; consecutiveFailures: number; createdAt: string; createdByName: string }
export interface WebhookSecret { webhook: Webhook; secret: string }
export interface WebhookInput { name: string; url: string; events: string[]; active: boolean }
export type DeliveryStatus = 'pending' | 'succeeded' | 'failed';
export interface Delivery {
  id: string; event: string; status: DeliveryStatus; attempts: number; lastStatusCode: number | null; lastError: string | null;
  createdAt: string; lastAttemptAt: string | null; deliveredAt: string | null; resendOf: string | null; payload: string;
}
export interface DeliveryPage { items: Delivery[]; total: number; page: number; pageSize: number }

export interface IntegrationApi {
  apiKeys(): Promise<ApiKey[]>;
  scopes(): Promise<ScopeOption[]>;
  createApiKey(body: ApiKeyInput): Promise<ApiKeySecret>;
  rotateApiKey(id: string): Promise<ApiKeySecret>;
  revokeApiKey(id: string): Promise<ApiKey>;
  events(): Promise<string[]>;
  webhooks(): Promise<Webhook[]>;
  createWebhook(body: WebhookInput): Promise<WebhookSecret>;
  updateWebhook(id: string, body: WebhookInput): Promise<Webhook>;
  deleteWebhook(id: string): Promise<void>;
  rotateSecret(id: string): Promise<WebhookSecret>;
  deliveries(id: string, page: number, pageSize: number): Promise<DeliveryPage>;
  resend(id: string, deliveryId: string): Promise<Delivery>;
  ping(id: string): Promise<Delivery>;
}

export function createIntegrationApi(gatewayUrl: string, getToken: TokenSource): IntegrationApi {
  const request = createHttp(`${gatewayUrl.replace(/\/$/, '')}/api/integration`, getToken);
  const send = <T,>(method: string, path: string, body?: unknown) => request<T>(path, { method, body: body === undefined ? undefined : JSON.stringify(body) });
  return {
    apiKeys: () => request('/api-keys'),
    scopes: () => request('/api-keys/scopes'),
    createApiKey: (body) => send('POST', '/api-keys', body),
    rotateApiKey: (id) => send('POST', `/api-keys/${id}/rotate`),
    revokeApiKey: (id) => send('POST', `/api-keys/${id}/revoke`),
    events: () => request('/webhooks/events'),
    webhooks: () => request('/webhooks'),
    createWebhook: (body) => send('POST', '/webhooks', body),
    updateWebhook: (id, body) => send('PUT', `/webhooks/${id}`, body),
    deleteWebhook: (id) => send('DELETE', `/webhooks/${id}`),
    rotateSecret: (id) => send('POST', `/webhooks/${id}/rotate-secret`),
    deliveries: (id, page, pageSize) => request(`/webhooks/${id}/deliveries${queryString({ page, pageSize })}`),
    resend: (id, deliveryId) => send('POST', `/webhooks/${id}/deliveries/${deliveryId}/resend`),
    ping: (id) => send('POST', `/webhooks/${id}/ping`),
  };
}

export const KEY_STATUS: Record<ApiKeyStatus, { label: string; kind: StatusKind }> = {
  active: { label: 'Active', kind: 'ok' },
  revoked: { label: 'Revoked', kind: 'none' },
  expired: { label: 'Expired', kind: 'warn' },
};
export const DELIVERY_STATUS: Record<DeliveryStatus, { label: string; kind: StatusKind }> = {
  pending: { label: 'Retrying', kind: 'info' },
  succeeded: { label: 'Delivered', kind: 'ok' },
  failed: { label: 'Failed', kind: 'fault' },
};

/** Events grouped by their prefix ("purchase_request" → its events), in the order the server lists them. */
export function eventGroups(events: string[]): { prefix: string; events: string[] }[] {
  const groups: { prefix: string; events: string[] }[] = [];
  for (const e of events) {
    const prefix = e.split('.')[0]!;
    const g = groups.find((x) => x.prefix === prefix);
    if (g) g.events.push(e);
    else groups.push({ prefix, events: [e] });
  }
  return groups;
}

/** The events a webhook's subscription covers: exact names, and "prefix.*" for a whole group. */
export function covers(subscribed: string[], event: string): boolean {
  return subscribed.some((s) => s === event || (s.endsWith('.*') && event.startsWith(s.slice(0, -1))));
}
