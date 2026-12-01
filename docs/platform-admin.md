# Platform admin: health, failed messages, announcements, invoices and branding

Milestone 07. The platform console's endpoints are on Tenancy (`/api/tenancy`). Client branding is in Access and Documents.

| Area | Who |
|---|---|
| Health and failed messages | Platform owner or support (`PlatformPolicies.Operate`; `/me` → `canOperate`) |
| Announcements | All platform staff read them; only the owner creates, changes or deletes them |
| Invoices | Platform owner or billing (`PlatformPolicies.ManageBilling`) |
| Client branding | The client's Owner changes it; everyone in the company sees it |

Every platform-staff change writes a platform audit entry (`GET /audit`).

## Health and failed messages

- **`GET /platform/health`:**
  - Checks Tenancy itself in process.
  - Calls every other service's `/health` (`Platform:Services`, default the 9 client services; service discovery `https+http://{name}`; 5 s timeout, no retries) and its dead-letter count.
  - Each service is `healthy`, `degraded`, `unhealthy` or `unreachable`, with a sentence. The summary status is the worst of them.
- **Failed messages (dead letters):**
  - A handler that fails every retry (3 quick ones, then after 30 s, 2 min and 10 min) moves the message to its service's `wolverine.wolverine_dead_letters`.
  - Every service maps `/platform/dead-letters` (list, `/count`, `POST /{id}/replay`, `DELETE /{id}`) from the messaging chassis.
  - The console uses Tenancy's `/platform/services/{service}/dead-letters…`. Tenancy forwards the caller's own token, so the service checks the role again, and Tenancy writes `dead_letter.replayed` or `dead_letter.discarded` to the platform audit.
  - The gateway refuses `/api/*/platform/dead-letters`, so no change skips the audit.
- **Audit timing:** for another service, Tenancy writes the audit entry after that service has done the replay or discard. If that save failed, the change would stand without an entry. It's rare, and the error shows as a failed request in Tenancy's logs.
- **Replay:** sets `replayable`. Wolverine's durability agent puts the message back on its queue within seconds. A second replay before that answers 409.

## Announcements

- **Fields:** title (up to 120 characters), message (up to 1,000), level `info` or `warn`, clients (empty means every client), start (default now) and an optional end.
- **State:** `scheduled`, `live` or `ended`. Ended ones can't be changed, only deleted.
- **Client apps:** `GET /api/tenancy/announcements/current` gives the live ones for the caller's company (from the `tenant_id` claim), warnings first. Support staff add `?clientId=`. For this, Tenancy accepts tenant-realm tokens too (`Auth:Tenant`).

## Invoices

- **Entered by hand:** there's no payment provider yet, and nothing is emailed.
- **Fields:** client, number (unique, e.g. INV-2026-0042), period start and end, amount (2 decimals), currency (ISO 4217), optional due date and note.
- **Life cycle:** draft (can be changed or deleted) → `POST /{id}/send` → sent → `POST /{id}/mark-paid` (`paidAt`, optional payment reference) → paid.
  - A sent invoice can't be changed. Enter a new one that corrects it.
- **List filters:** `GET /invoices?clientId=&status=draft|sent|paid|overdue`. "Overdue" means sent and past its due date.

## Client branding

- **Access:**
  - `GET /branding`, and `branding` in `GET /me`, give `displayName` (falls back to the company name), `customDisplayName`, `defaultTheme` (`system|light|dark`), `logoUrl` and `logoRevision`.
  - `PUT /branding` (Owner only) sets the display name (empty means the company name) and the default theme. It's in the client's audit log as `branding.changed`.
  - The apps use the default theme for people whose own theme is `system`.
- **Documents:**
  - `PUT /branding/logo` (Owner only, multipart `file`) takes PNG, JPEG or WebP up to 1 MB. SVG isn't accepted, because it can carry scripts.
  - Each upload is a new revision and a new blob, and the old one is deleted. `DELETE /branding/logo` removes the logo.
  - `GET /branding/logo` gives a signed link, valid for 1 hour and usable in an `<img>` without a token.
  - Documents publishes `BrandingLogoChanged`, so Access knows the revision and `/me` can return `logoUrl` (`/api/documents/branding/logo?v={revision}`).
