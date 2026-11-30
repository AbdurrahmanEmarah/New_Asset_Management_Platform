# Search

Milestone 06. The contract is [search](contracts/search.openapi.json). Through the gateway it's at `/api/search/search`.

| Service | Port | Database | Owns |
|---|---|---|---|
| Search | 5209 | `searchdb` | A full-text index of assets, work orders and parts, plus site names |

## The API

- `GET /search?q=&types=asset,work_order,part&limit=20` returns `{ items: [{ type, id, title, subtitle, link, siteName }], indexing }`.
- **Matching:** `q` needs at least 2 characters. Every word must match the start of a word in the result ("pmp 0000" finds PMP-000012). Accents and case are ignored ("cafe" finds "Café").
- **Ranking:** title matches rank first.
- **Limits:** `limit` is 1 to 50.
- `indexing` is true for about 30 seconds after a company's first search, while the other services send their data. The apps can say "Still building the search index".

| Type | Title | Subtitle | Searched | Link |
|---|---|---|---|---|
| `asset` | tag name | type · Retired · location | tag, name, type, location, field values | `/assets/{id}` |
| `work_order` | number title | status · assignee | number, title, status, assignee | `/work-orders/{id}` |
| `part` | number name | category · unit · Archived | number, name, category, unit | `/inventory/parts/{id}` |

## Who sees what

Each result type keeps the rules of the service that owns it, applied in the query:

- **Assets:** "View assets" at the asset's site.
- **Work orders:**
  - Planners (approve, assign or close at the site) see every work order there.
  - Everyone else with "View work orders" or "Raise work requests" sees the ones they requested or are assigned to, at sites where they hold that permission.
- **Parts:** "View parts and stock" (the catalogue is company-wide).
- **Support passes:** they see everything, read-only, and every request is audited as usual.

## How the index stays current

- **Inputs:** Search listens to `AssetChanged` (Assets), `WorkOrderStatusChanged` (Work Orders; edits publish it too, with the same status), `PartChanged` (Inventory) and `SiteCreated`/`SiteUpdated` (Access).
- **Saving:** each document is saved with one upsert ordered by time, so repeated or late events never overwrite newer data.
- **First search of a company:** Search publishes `SearchIndexRequested`. Assets, Work Orders, Inventory and Access then send their current data again, which covers companies from before Search existed.
- **The index:** one `tsvector` per document (title weighted A, the rest B), built with the `simple` configuration on text with accents removed (`unaccent`), and stored in a GIN index. Hyphens, underscores and slashes become spaces first, so tags like `PMP-000012` split into words.
- **Azure:** the migration runs `CREATE EXTENSION unaccent`. Azure PostgreSQL Flexible Server needs `UNACCENT` on its `azure.extensions` allow-list.
