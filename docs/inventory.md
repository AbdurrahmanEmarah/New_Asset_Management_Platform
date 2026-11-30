# Inventory and parts

Milestone 05. The contract is [inventory](contracts/inventory.openapi.json). Through the gateway it's under `/api/inventory/**`.

| Service | Port | Database | Owns |
|---|---|---|---|
| Inventory | 5208 | `inventorydb` | Parts catalogue, stores, stock levels, the stock ledger, parts planned on work orders, purchase requests |

## Parts and stores

- **Parts** are a company-wide catalogue. Each has a number (unique per client, case-insensitive), name, description, unit, category, the asset types it fits (`compatibleTypeIds`; empty means any), a unit cost, and active or archived.
  - **Units:** `each` (also `ea`, `pc`, `pcs`) takes whole numbers. Other units (m, l, kg…) take up to 3 decimals.
  - **The unit** can't change while there's stock.
  - **Archiving** a part needs zero stock and nothing reserved. Archived parts can't be received, planned or ordered, until they're restored.
- **Stores** belong to a site, and a site can have several.
  - Sites come from Access events (`SiteCreated`/`SiteUpdated`).
  - A client from before Inventory existed gets its sites once, through `InventorySitesRequested`. The first store request answers 409 "still being loaded" while that happens.
  - A store can't move site. A store with reserved stock can't be closed. A closed store takes no movements.
- **Stock levels** are per part per store: on hand, reserved, free (on hand minus reserved), minimum level, reorder quantity and bin.

## The ledger

- Every change of on hand is a **movement**: receive, issue (optionally to a work order), return, adjust (a counted quantity or a ± change, with a reason), or transfer (an out/in pair sharing a `transferId`).
- `GET /movements?kind=transfer` lists both halves of transfers; `transfer_out` or `transfer_in` lists one side.
- The ledger is **append-only**. A database trigger refuses UPDATE and DELETE on `stock_movements` for every login, so corrections are adjustments.
- **On hand never goes below zero.** A movement that would take it there answers 409 with a sentence ("Only 6 each … are on hand in Main store, so 7 can't be taken out.").
- Each change locks the part's stock level (`SELECT … FOR UPDATE`) in its transaction, so parallel issues can't spend the same stock (tested with 12 at once).
- Transfers lock in a fixed order, so two opposite transfers can't deadlock.
- Every movement writes to the client's audit log (`stock.received`, `stock.issued`, `stock.returned`, `stock.adjusted`, `stock.transferred`).

## Parts on work orders

**Inventory owns them.** A part line on a work order *is* a reservation, so it lives next to the stock it reserves, and adding one is checked and saved in one locked transaction. Work Orders' API doesn't change; the apps call Inventory's endpoints from the work order screen.

- `GET/POST /work-orders/{workOrderId}/parts` and `PUT/DELETE …/{lineId}`. A line is {part, store, planned, used, state}.
- **Planning reserves** the quantity in the store. If not enough is free, the answer is 409: "Only 6 each … are free in Main store (4 reserved for other work). Plan less, choose another store, or receive more first."
- **Used:** record the quantity actually used (`usedQuantity`, at most the planned quantity; raise the planned quantity first to reserve more).
- **Completed** (`WorkOrderCompleted`): each planned line releases its reservation and issues the used quantity, or the planned one if none was recorded. The issue is a movement linked to the work order and done by the person who completed it. Each line is handled once, so redelivery changes nothing.
  - If someone adjusted the stock away meanwhile, only what's there is issued. The shortfall is logged and written to the audit log; on hand never goes negative.
- **Cancelled** (`WorkOrderStatusChanged` to cancelled): planned lines are released.
- **Who plans parts:** the work order's assignee, a planner (`workorders.assign`) at its site, or someone with `inventory.manage` there. Lines change only while the work order is open, and the store must be one the person can see.
- **Where work orders come from:** Inventory keeps a copy of each one from Work Orders' status events, saved with one upsert so older news never wins. A work order it hasn't heard of yet is fetched from Work Orders (`GET /workorders/{id}` with the caller's token).

## Low stock

- When free stock drops below a part's minimum level in a store, Inventory publishes `StockLow`, at most once per part per store per UTC day (recorded in `low_stock_notices`).
- Notifications turns it into a `low_stock` site notice for everyone whose roles grant `inventory.manage` at the store's site. The link is `/inventory/stock?store=<storeId>&low=1`.
- `GET /stock?low=true` lists what's low now.

## Purchase requests

- They go draft → submitted → approved or rejected → received. Each request is for one store, and numbers look like `PR-000001`.
- Lines are {part, quantity, unitCost}; the unit cost defaults to the catalogue's.
- **Drafting, editing (drafts only), submitting and receiving** need `inventory.manage` at the store's site. **Approving and rejecting** (with a reason) need `purchasing.approve` there.
- **Receiving** books every line into the store as a receive movement, with the unit cost and the request id.
- Responses carry `actions: [{ action, cannotReason }]`, like work orders.

## Permissions and site scope

| Permission | Lets you |
|---|---|
| `inventory.read` | See parts, stores at your sites, stock, the ledger |
| `inventory.manage` | Edit the catalogue, add and change stores, move stock, set minimums, draft and receive purchase requests (at your sites) |
| `purchasing.approve` | Approve or reject purchase requests (at your sites) |

- **Built-in roles:** Storekeeper has read and manage. Maintenance Planner, Technician, Asset Manager and Viewer have read. Owner and Admin have everything.
- Migration `InventoryPermissions` renamed `inventory.write` to `inventory.manage` in existing roles and gave Admin `purchasing.approve`.
- **Site scope:** people see only stores (and their stock, movements and purchase requests) at sites where their roles grant an inventory permission. The parts catalogue is company-wide.
- Support passes work as everywhere else, and everything is audited.
