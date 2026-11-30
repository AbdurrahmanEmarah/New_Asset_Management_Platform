# Work orders and planned maintenance

Milestone 04. The contract is [workorders](contracts/workorders.openapi.json). Through the gateway it's under `/api/workorders/**`.

| Service | Port | Database | Owns |
|---|---|---|---|
| Work Orders | 5206 | `workordersdb` | Work orders, PM schedules, meter readings, a copy of each asset (tag, name, type, site) |

## Work orders

- **Fields:** an asset (required), title, description, priority (`low`, `normal`, `high`, `urgent`), due date, requester, assignee, checklist (steps with an optional reading unit), notes and labour entries (minutes).
- **Numbers:** `WO-000001`, per client. They're taken from a counter in the same transaction, so parallel requests never share a number.
- **Site scope comes from the asset.** A work order has the asset's site. When the asset moves, its open work orders move with it (`AssetChanged`).
- **Life cycle:** Requested → Approved → Assigned → InProgress ⇄ OnHold → Completed → Closed.
  - Cancel works from Requested, Approved or Assigned.
  - Reopen goes from Completed back to InProgress.
  - Each move has its own endpoint (`POST /workorders/{id}/approve|assign|start|hold|resume|complete|close|cancel|reopen`).
  - The wrong status answers **409** with the domain sentence (`CannotXReason()`). A caller who isn't allowed to make the move gets **403** with a sentence.
  - Every response lists `actions: [{ action, cannotReason }]`, so the apps can disable each button and show the reason.
- **Lists:** `GET /workorders` filters by status, siteId, assigneeId, assetId, overdue, mine, search, and due date: `dueAfter` (on or after) and `dueBefore` (before, not on), both `YYYY-MM-DD`. "Due this week" is `dueAfter=<Monday>&dueBefore=<next Monday>`. Results are paged (`page`, `pageSize` up to 200).
- **Completing** needs every checklist step done. A step with a unit needs a reading before it can be ticked. Completion stores the readings as meter readings and publishes `WorkOrderCompleted`.
- **Audit:** every change publishes `ClientActivityRecorded` (to the client's audit log in Access) in the same transaction. Status moves also publish `WorkOrderStatusChanged`.

## Who sees and does what

| Permission | Lets you |
|---|---|
| `workorders.read` | See work orders (your own only, unless you manage work at the site) |
| `workorders.request` | Raise requests; edit or cancel your own while it's still Requested |
| `workorders.approve` | Approve and cancel |
| `workorders.assign` | Assign people; step in to start, hold, resume or complete |
| `workorders.complete` | Do the work when you're the assignee; be chosen as an assignee |
| `workorders.close` | Close and reopen |
| `pm.manage` | Manage PM schedules |

- **Visibility:** someone with approve, assign or close at a site sees every work order there. Everyone else sees only the ones they requested or are assigned to.
- **Assignees:** only people whose role assignments grant `workorders.complete` at the asset's site. Work Orders asks Access (`GET /internal/people`, with the caller's own token); `GET /workorders/assignees?assetId=` shows the list.
- **Built-in roles:** Maintenance Planner has all of them; Technician has read, request and complete; Requester has read and request. Migration `WorkOrderPermissions` renamed `workorders.create` to `workorders.request` in existing roles and gave the built-in roles the new permissions.
- **Support passes** work as everywhere else: read-only passes can GET; change passes act; everything is audited.

## PM schedules

- **Target:** one asset (`assetId`), or every live asset of a type at a site (`assetTypeId` + `siteId`).
- **Interval:** every N `days`, `weeks`, `months`, or `meter` units (`meterUnit`, e.g. `h`).
- **Template:** title, description, priority, checklist.
- **Lead time:** `leadDays` (default 7) raises the work order before it's due. `autoApprove` raises it as Approved instead of Requested.
- **The generator:**
  - A hosted service runs hourly (`PmGenerator:IntervalMinutes`; `0` switches it off) for each client in `pm_clients`. That table holds only client ids and has no row-level security.
  - `POST /pm-schedules/run` runs it for the caller's client.
  - Runs are **idempotent**. A client's runs take an advisory lock, and a schedule never has two open work orders for one asset (checked, and enforced by a unique partial index).
  - A calendar schedule's due date moves past today when it raises one, so a long pause doesn't create a backlog.
- **Meter schedules** raise when the latest reading in the unit is at least `every` above the reading that raised the last one (0 at first).
- **Readings:** `GET/POST /assets/{assetId}/readings`. They also come from completed checklist steps.
- A schedule with open work orders can't be deleted (409); pause it with `active: false`.

## Events

| Event | From → to | What happens |
|---|---|---|
| `AssetChanged` | Assets → Work Orders | On create, edit, move and retire. Work Orders keeps its copy with one upsert, so parallel or repeated deliveries are safe and older news (an earlier `changedAt`) never overwrites newer. |
| `AssetsRequested` | Work Orders → Assets | Sent once for a client from before Work Orders existed. Assets re-sends `AssetChanged` for every asset. |

**An asset Work Orders has no copy of yet** (brand new, or from before Work Orders existed): Work Orders asks Assets for it (`GET /assets/{id}` with the caller's token) and keeps the answer, so work can be raised on it at once.
- Only an asset that Assets doesn't show the caller (it doesn't exist, or it's at another site) answers 404.
- If Assets can't answer (it's down, or the caller lacks "View assets"), the request answers 409 "This asset is still being loaded into work orders. Try again in a few seconds."
| `WorkOrderStatusChanged` | Work Orders → Notifications | Each status move or reassignment, with the requester, assignee and actor ids. |
| `WorkOrderOverdue` | Work Orders → Notifications | Once per open, past-due work order per day, from the hourly background run. |
| `WorkOrderCompleted` | Work Orders → Assets | Assets sets `lastServicedAt` and adds an entry to `GET /assets/{id}/history`. Redelivery adds nothing. |
