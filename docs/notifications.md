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

## Push notifications to the field app (milestone 08)

### Devices

- **`POST /devices`** takes `{ token, platform: ios|android }`:
  - `token` is the Expo push token (`ExponentPushToken[…]`).
  - The field app sends it after sign-in and on every start.
  - It's idempotent: one row per client and token.
  - A token registered by someone else moves to the person who registers it now (someone else signed in on that phone).
- **`DELETE /devices/{token}`** takes the URL-encoded token, at sign-out. It removes only your own phone, and answers 204 even when the phone wasn't registered.
- **Refused (403 with a sentence):**
  - Under a support pass, phones belong to the company's own people.
  - With an API key, there's no person to push to.
- **Storage:** `push_devices` is per client with row-level security.
  - A row also holds a copy of the person's site-notice audiences (`workorders.assign` and `inventory.manage`, with their sites), refreshed at each registration.
  - Role changes therefore reach push at the person's next app start. The in-app list is always current.

### Sending

- **What's pushed:** every new notification (assigned, status_changed, overdue, low_stock).
  - A personal one goes to all of that person's phones.
  - A site notice goes to every phone whose audience covers that site.
  - Title and body are the notification's own. `data` is `{ link, kind, id }`, so the app can open the right screen.
- **How:**
  - The notifications are saved with a local `PushNotifications` command (outbox, same transaction).
  - That command turns into `SendExpoPush` batches of up to 100 messages, each sent and retried on its own.
  - Retries: no answer, 429 or 5xx is retried after 0.2 s, 1 s and 5 s, then after 30 s, 2 min and 10 min, then the batch goes to the dead letters, which the platform console's Health page shows.
  - Tokens Expo answers with `DeviceNotRegistered` (app removed) are deleted. Other per-message errors are logged.
- **Configuration:**

  | Setting | Default | Meaning |
  |---|---|---|
  | `Push:Enabled` | `false` | Off locally, in tests' defaults and in CI, so nothing calls Expo. Turn it on in Azure. |
  | `Push:ExpoAccessToken` | none | Only if the Expo project has enhanced push security on (sent as Bearer). Keep it in Key Vault. |
  | `Push:ExpoUrl` | `https://exp.host/--/api/v2/push/send` | Tests point it at a fake. |

- **Network:** Notifications needs outbound HTTPS to `exp.host`.
