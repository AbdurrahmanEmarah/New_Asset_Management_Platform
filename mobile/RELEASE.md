# Releasing Inventra Field

The app is ready to build with Expo's build service (EAS). Nothing here is needed for development or CI: you only need an Expo account when you want an installable app.

## What's already set up

| What | Where |
|---|---|
| Name, version 1.0.0, build numbers (iOS `buildNumber`, Android `versionCode`) | `app.json` |
| App id `app.inventra.field` (a **placeholder**, see below) | `app.json`: `ios.bundleIdentifier` and `android.package` |
| Icon, Android adaptive and themed icon, light and dark splash | `assets/`, drawn by `scripts/make-icons.py` from the theme colours |
| Build profiles: `development`, `preview` (installable APK / iOS ad hoc), `production` | `eas.json` |
| Server and sign-in addresses per profile | `eas.json`: `EXPO_PUBLIC_API_URL`, `EXPO_PUBLIC_AUTH_ISSUER` |
| Push notifications | Turn on by themselves once `eas init` has added a project id |

## Before the first build

1. **App id.** `app.inventra.field` is a placeholder. Use a reversed domain you own (for example `com.yourcompany.inventra`) in both `ios.bundleIdentifier` and `android.package` in `app.json`. Decide before the first store upload: the stores never let it change afterwards.
2. **Server addresses.** In `eas.json`, replace `https://api.example.com` and `https://login.example.com/realms/inventra` in the `preview` and `production` profiles with your gateway and sign-in addresses. The `development` profile uses the PC's network address; change `192.168.1.20` to yours (find it with `ipconfig`).
3. **Sign-in.** The `field-app` client in Keycloak already allows `inventra://auth/callback`. Nothing to do.
4. **Artwork (optional).** Replace the PNGs in `assets/` with designed ones of the same size, or change a colour in `scripts/make-icons.py` and run `python scripts/make-icons.py`.

## Build an Android test app (APK)

In PowerShell:

```powershell
cd C:\path\to\New_Asset_Management_Platform\mobile
npm.cmd install
```

1. Create a free account at https://expo.dev/signup.
2. Sign in from the PC (eas-cli is Expo's build tool; npx downloads it):

   ```powershell
   npx.cmd eas-cli@latest login
   ```

3. Link the app to a new Expo project. This writes `extra.eas.projectId` into `app.json`; commit that change.

   ```powershell
   npx.cmd eas-cli@latest init
   ```

4. Build:

   ```powershell
   npx.cmd eas-cli@latest build -p android --profile preview
   ```

   The build runs on Expo's servers (about 10–20 minutes; the free plan queues). When it is done, the terminal shows a link and a QR code.

5. **Install on a phone:** open the link on the Android phone (or scan the QR code), download the APK and open it. Android asks to allow installing apps from your browser: allow it once, then install. Sign in as a technician.

For later versions, raise `version` in `app.json` (for example `1.0.1`) and raise `android.versionCode` and `ios.buildNumber` by one. The `production` profile raises the build numbers by itself.

## Push notifications

- After sign-in the app asks for permission and registers the phone with Inventra. Without a project id (before `eas init`) it skips this, and **Me** says push isn't set up in this build.
- **Android** needs a Firebase project for delivery. Expo's guide (search "Expo FCM credentials") walks through creating one and uploading its key with `npx.cmd eas-cli@latest credentials`.
- **iOS** needs a paid Apple Developer account. EAS creates the push key for you during the first iOS build.
- Tapping a notification about a work order opens that job.

## iPhone and the stores

- **iPhone test builds** (`--profile preview -p ios`) need an Apple Developer account, and the iPhone's id registered with `npx.cmd eas-cli@latest device:create`.
- **Store builds:** `npx.cmd eas-cli@latest build -p all --profile production`, then `npx.cmd eas-cli@latest submit`. Google Play and the App Store each need their own developer account.
