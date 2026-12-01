# Inventra Field (mobile app)

The technicians' app: my jobs, job checklist and readings, complete a job, and scan an asset's QR tag. Built with Expo (SDK 58), Expo Router and TypeScript.

Signed in, the app uses the real Access, Assets, Documents and Work Orders APIs through the gateway. **Use sample data** (development only) runs everything on sample APIs (`src/api/mock*.ts`) instead.

To build an installable app (APK) for phones, see [RELEASE.md](RELEASE.md).

## Run it on your PC (Windows PowerShell)

You need Node.js 22 or newer.

```powershell
cd C:\path\to\New_Asset_Management_Platform\mobile
npm.cmd install
npx.cmd expo start --web
```

The app opens at http://localhost:8081. Without sign-in settings it says what is missing; press **Use sample data (development only)** to look around.

## Run it on your phone (Expo Go)

1. Install **Expo Go** from the App Store or Google Play.
2. Put the phone on the same Wi-Fi as the PC.
3. On the PC:

   ```powershell
   cd C:\path\to\New_Asset_Management_Platform\mobile
   npx.cmd expo start
   ```

4. Scan the QR code in the terminal: with the Camera app on iPhone, or from inside Expo Go on Android.

If the phone can't connect (company Wi-Fi often blocks it), run `npx.cmd expo start --tunnel` instead. If Windows Firewall asks, allow Node.js on private networks.

## Sign-in (Keycloak)

The app signs in to the Keycloak realm `inventra` with the code flow and PKCE (no client secret).

1. Copy the settings file and fill it in:

   ```powershell
   Copy-Item .env.example .env.local
   notepad .env.local
   ```

   | Setting | Example |
   |---|---|
   | `EXPO_PUBLIC_AUTH_ISSUER` | `http://localhost:18080/realms/inventra` |
   | `EXPO_PUBLIC_AUTH_CLIENT_ID` | `field-app` |
   | `EXPO_PUBLIC_API_URL` | The gateway's http address from the Aspire dashboard, e.g. `http://localhost:5200` |

2. Restart `npx.cmd expo start` (Expo reads these when it starts).

The `field-app` client in Keycloak must be a **public** client with **Standard flow** on and these valid redirect URIs:

- `http://localhost:8081/*` (web)
- `inventra://auth/callback` (development and store builds)

Expo Go uses its own `exp://…` address; the realm's `field-app` client allows `exp://*` for development, so nothing extra is needed.

After sign-in the app calls `GET /api/access/me`. If the server answers 403, its reason is shown on the sign-in screen as written. Changing the theme on **Me** also saves it to your account (`PUT /api/access/me/preferences`).

For the web build the gateway must allow the origin `http://localhost:8081` (CORS).

On a phone, `localhost` means the phone itself. Put the PC's IP address in **both** `EXPO_PUBLIC_AUTH_ISSUER` and `EXPO_PUBLIC_API_URL` (for example `http://192.168.1.20:18080/realms/inventra` and `http://192.168.1.20:5200`). Find the IP with `ipconfig` (the IPv4 address of your Wi-Fi adapter).

The phone app keeps you signed in: the refresh token is stored in the phone's secure storage (Keychain / Keystore), refreshed before it expires, and removed when you sign out. In a web browser the sign-in lasts only until the tab closes.

## Assets

Scan an asset's QR tag (or type the tag) to open it: name, tag, type, status, location, its fields, and its documents. Tap a document to open it. **Add a photo** takes a picture with the camera and uploads it to the asset (up to 25 MB); without signal the photo waits on the phone and uploads later. With **Use sample data** the assets come from sample data too (try `INV-00417`).

## Jobs

**My jobs** lists the work orders assigned to you (Open or Overdue). A job shows its asset (tap to open it), priority, due date, and the moves the server allows: Start, Put on hold (with a reason), Resume and Complete (with an optional note). A move that isn't possible says why. Tick checklist steps; a step with a unit needs its reading first. Add notes, log labour minutes, and add photos (they go to the job's asset). From an asset you can **Report a fault**, if your role lets you raise requests.

## Parts

A job's **Parts** section lists the parts planned on it (from Inventory). **Add a part**: search by number or name, pick a store at the job's site that has it free, then a quantity. "each" takes whole numbers; other units up to 3 decimals ("8,4" works). **Record used** saves the quantity actually used (0 releases the part); **Remove** takes the line off. A part planned without signal is saved on the phone and can be changed once it has been sent. Scanning a part label (the part number in the QR) opens the part with its stock in each store.

## Offline

Every change (start, hold, resume, complete, ticking a step with its reading, notes, labour, parts, photos) is saved on the phone first and sent in order. Without signal the app shows **"Offline: N changes saved on this phone"** and retries every 15 seconds. If the server refuses a change (for example someone else put the job on hold), the app shows the server's reason and asks you to review the job: later changes to that job wait until you choose **Send again** or **Discard**. Changes to other jobs carry on.

To try it, press the Wi-Fi icon on **My jobs**: the sample API then behaves as if there were no signal.

## Settings and About

**Me** shows the theme, the changes waiting on the phone, and whether push notifications are on (or why not). **About this app** shows the version, build and server, and lets you sign out. If a screen crashes, the app shows "Something went wrong" with **Restart**; changes saved on the phone are kept. Photos are deleted from the phone once their upload is confirmed, and leftovers older than 7 days are removed at start.

## Checks

```powershell
npm.cmd run typecheck
npm.cmd run lint
npm.cmd test
```

## Layout

| Path | What |
|---|---|
| `app/` | Routes (Expo Router). Each file re-exports a screen from `src/screens`. |
| `src/api/` | The API types the app expects, and the sample implementation. |
| `src/offline/` | The offline queue (`queue.ts`) and its React provider. |
| `src/theme/` | Tokens (same names and values as `web/shared/theme/tokens.css`, checked by a test), System / Light / Dark. Dark (Control Room) is the default. |
| `src/ui/` | Shared parts: `Button` (with `disabledReason`), status pills, loading / error / empty states, the offline banner. |
