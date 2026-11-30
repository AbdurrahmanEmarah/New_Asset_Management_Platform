# In-app notifications

The contract is [notifications](contracts/notifications.openapi.json). Through the gateway it's under `/api/notifications/**`. There's no email and no preferences yet.

| Service | Port | Database | Owns |
|---|---|---|---|
| Notifications | 5207 | `notificationsdb` | Notifications and who has read them |

## What people are told

| Kind | When | Who |
|---|---|---|
| `assigned` | A work order is assigned, or given to someone else (`WorkOrderStatusChanged` with `assigneeChanged`) | The new assignee |
| `status_changed` | A work order the person requested changes status | The requester |
| `low_stock` | Free stock of a part in a store drops below its minimum (`StockLow`, at most daily per part and store) | Everyone whose roles grant `inventory.manage` at the store's site, or at every site |
| `overdue` | Daily, for each open work order past its due date (`WorkOrderOverdue`) | The assignee; if nobody is assigned, the planners at the site: everyone whose roles grant `workorders.assign` there, or at every site |

- Nobody is told about their own action.
- Each event makes at most one notification, however often it's delivered: there's a unique dedupe key per client. Overdue notices are keyed per work order per day.
- **Where overdue comes from:** Work Orders' hourly background run (the same one that runs PM generation) publishes `WorkOrderOverdue` at most once per work order per UTC day. It records that in `overdue_notices` in the same transaction.
- **Site notices** (overdue with no assignee) are stored once for the site. Who sees them is worked out when they read the list, from their current role assignments. Each person marks them read separately.

## API

- `GET /notifications?unreadOnly=true&page=1&pageSize=20` returns `{ items: [{ id, at, kind, title, body, link, read }], total, unread, page, pageSize }`, newest first. `pageSize` is at most 100. `unread` is always the caller's total unread count, for the bell.
- `POST /notifications/{id}/read` returns the notification with `read: true`. Doing it twice is harmless. Someone else's notification answers 404.
- `POST /notifications/read-all` returns `{ marked }`.
- `link` is an app path, e.g. `/work-orders/{id}`.
- Any member of the company can use these, and they see only their own. Under a support pass the list is empty: notifications belong to people, not to the company.

## Events

- **In:** `WorkOrderStatusChanged` and `WorkOrderOverdue` from Work Orders, and `StockLow` from Inventory. `WorkOrderStatusChanged` gained title, siteId, requesterId, assigneeId, assigneeName, actorUserId and assigneeChanged. These are additive: older messages read them as empty.
- **Out:** `NotificationCreated`, for push or email later. Nothing listens yet.
