# Reports, exports and the audit explorer

Milestone 06. Each report lives in the service that owns its data. All of them need **"View reports"** (`reports.view`) plus the data's own read permission, and they follow site scope.

## Common rules

- **Format:** `format=json` (the default, for the dashboard charts), `csv` or `xlsx`. Pure exports take only `csv` or `xlsx`.
- **CSV files:**
  - UTF-8 with a BOM, so Excel shows accents.
  - Values with commas or quotes are quoted.
  - A cell starting with `=`, `+`, `-` or `@` (that isn't a number) gets a leading `'`, so a formula can't run when the file is opened.
- **XLSX:** written with MiniExcel (MIT).
- **Row limit:** 100,000 rows. A bigger export answers 409: "This export would have N rows, more than the 100,000 allowed. Narrow it with the filters…". It's never cut short silently.
- **Periods:** `from` and `to` are UTC days (`YYYY-MM-DD`), both included. The default is the last 12 months, and the longest is 3 years.

## Assets (`/api/assets`)

- **`GET /assets/export?format=csv|xlsx`:** the register, with the same filters as the list (`typeId`, `siteId`, `status`, `parentId`, `search`, `includeRetired`).
- **Columns:** tag, name, type, status, site, location, parent, last serviced, created, updated, retired, then one column per field of the types in the export. A field key shared by types is one column.

## Work orders (`/api/workorders`)

Reports cover every work order at the sites where the caller can view work orders, not only their own.

| Endpoint | What |
|---|---|
| `GET /reports/work-orders` | History of work raised in the period. Filters: `siteId`, `status`, `assetTypeId`. JSON is paged (`page`, `pageSize` up to 500). Columns include planned/unplanned, asset, type, site, people, dates, labour minutes and hours on hold. |
| `GET /reports/pm-compliance` | Planned maintenance due in the period, per site and month. Counts **on time** (completed by the due date), **late**, **missed** (open after the due date) and **pending** (open, not due yet). Compliance % = on time / (due − pending). Cancelled work isn't counted. |
| `GET /reports/mttr` | Mean (and longest) hours from raised to completed, per asset type, for unplanned work completed in the period. |
| `GET /reports/downtime` | Hours each asset's work orders spent on hold within the period, most first. |

- **Status history:** work orders keep it from milestone 06 on (the `history` column), and downtime and hours on hold come from it. Older work orders have none.
- **Site names:** read from Access (`GET /sites`, with the caller's token). If Access can't answer, they're blank.

## Inventory (`/api/inventory`)

| Endpoint | What |
|---|---|
| `GET /reports/stock-valuation` | On hand × catalogue unit cost. JSON gives one row per store (parts in stock, value). The file gives one line per part per store. Filters: `siteId`, `storeId`. |
| `GET /reports/parts-usage` | Parts used on work orders in the period (issued minus returned), by `groupBy=work_order` (default), `asset` or `part`. Filter: `siteId`. |
| `GET /movements/export` | The stock ledger as a file. Filters: `storeId`, `partId`, `workOrderId`, `kind`, `from`, `to`. |

## Audit explorer (Access, `/api/access`)

Needs **"View the audit log"** (`audit.view`). Owner, Admin and Viewer/Auditor have it.

- **`GET /audit`:** newest first, paged with `before` (the last id you have) and `take` (up to 200).
- **Filters:**
  - `actor` (name contains)
  - `actorKind` (user, support, platform, system)
  - `action` (a prefix)
  - `subjectType`, `subjectId`
  - `supportPassId`, `supportOnly=true`
  - `from`, `to`
- **Action prefixes:** `asset.`, `type.`, `document.`, `workorder.`, `pm_schedule.`, `meter.`, `stock.`, `part.`, `store.`, `workorder_part.`, `purchase.`, `user.`, `role.`, `site.`, `support.`
- **`GET /audit/export.csv`:** the same filters, as CSV.
