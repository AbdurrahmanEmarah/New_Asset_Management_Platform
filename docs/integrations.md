# Integrations: import, API keys and webhooks

Milestone 07. These let a client bring in their existing asset list and connect their own systems (ERP, BI, ticketing) to Inventra.

## Asset import (Assets, `/api/assets`)

All steps need **"Create and edit assets"** (`assets.write`) at the sites in the file.

1. **`GET /types/{id}/import-template?format=csv|xlsx`** gives a file with the type's columns:
   - The fixed columns are Name, Status, Site (code or name), Location and Parent tag.
   - Then one column per field, headed by the field's label.
2. **`POST /imports`** (multipart `file`, form field `typeId`):
   - Accepts CSV (comma or semicolon, UTF-8) or XLSX, up to 5,000 rows and 10 MB.
   - Columns are matched by label or key.
   - Nothing is saved yet. The answer is a preview: every row with its values and its problems in plain sentences ("Site \"XY\" isn't one of your sites. Use a site code such as PL.").
3. **`GET /imports/{id}`** shows the preview again.
4. **`POST /imports/{id}/commit`** is all or nothing:
   - It refuses (409) while any row has a problem, or when the plan's asset limit would be passed.
   - Tag numbers are taken in one block. One `asset.imported` audit entry is written, and each asset is published as `AssetChanged` with change `created`. Search, webhooks and the plan's usage count update from that event.

## API keys (Integration, `/api/integration`)

- **Who:** managed by people with **"Integrations and API keys"** (`integrations.manage`).
- **Endpoints:**
  - `GET /api-keys` lists the keys.
  - `GET /api-keys/scopes` lists the permissions a key can be given.
  - `POST /api-keys` makes a key.
  - `POST /api-keys/{id}/rotate` gives the key a new secret.
  - `POST /api-keys/{id}/revoke` turns the key off for good.
- **Scopes:**
  - A key holds a subset of permissions, plus optional sites (empty means every site), plus an optional expiry of at most 3 years.
  - The maker must hold every scope at every chosen site themselves.
  - A key can never manage users, roles, settings, keys or the audit log.
- **The secret:**
  - It has the form `ik_{clientId}_{secret}` and is shown once, when the key is made or rotated.
  - Only its SHA-256 hash is stored. The list shows the last 4 characters.
- **Use:** send `Authorization: ApiKey ik_…` to any client API through the gateway.
  - Every service checks the key with Integration (`POST /internal/api-keys/resolve`). Answers are cached for 30 s and refusals for 10 s, so a revoked or rotated key stops working within 30 seconds.
  - The key acts as actor kind `api_key`, and its actions show in the audit log under the key's name.
- **Rate limit:** each key may make 600 requests a minute at the gateway (`ApiKeys:RequestsPerMinute`). After that the answer is 429 with `Retry-After: 60` and a sentence. People signed in to the apps aren't limited.

## Webhooks (Integration, `/api/integration`)

- **Who:** managed by people with `integrations.manage`.
- **Endpoints:** `GET/POST /webhooks`, `PUT/DELETE /webhooks/{id}`, `POST /webhooks/{id}/rotate-secret`, `GET /webhooks/{id}/deliveries`, `POST /webhooks/{id}/deliveries/{deliveryId}/resend`, and `POST /webhooks/{id}/ping`.
- **Events** (`GET /webhooks/events`):
  - `asset.created`, `asset.changed`, `asset.retired`
  - `workorder.status_changed`, `workorder.completed`
  - `stock.low`
  - `purchase_request.drafted|submitted|approved|rejected|received`
  - A subscription can also use a prefix such as `asset.*`.
- **URL:** HTTPS only, to a public address. Private, loopback and link-local addresses are refused when the webhook is saved and again, after DNS, at every delivery. Redirects aren't followed.
- **Payload:** `{ id, event, occurredAt, clientId, data }`. The `id` is the delivery id.
- **Headers:**
  - `X-Inventra-Event` and `X-Inventra-Delivery`.
  - `X-Inventra-Signature: t={unix seconds},v1={hex HMAC-SHA256 of "{t}.{body}"}`, keyed with the webhook's secret (`whsec_…`, shown once).
  - Receivers should compute the HMAC over the raw body, compare in constant time, and reject a `t` more than 5 minutes from their clock, so a captured delivery can't be replayed. A resend is a new delivery with a new `t`, so it still passes.
- **Retries:**
  - A 2xx answer within 10 s is success.
  - Anything else is retried after 1 min, 5 min, 30 min, 2 h and 6 h (`Webhooks:RetryDelaysSeconds`).
  - After 5 deliveries in a row fail for good, the webhook is turned off with a reason. This publishes `WebhookDisabled` and writes an audit entry.
  - Turning the webhook back on resets the count.
- **Backfills:** an asset re-sent with no change, or a work order re-sent with the same status, sends nothing.
