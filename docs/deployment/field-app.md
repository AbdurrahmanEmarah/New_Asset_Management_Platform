# Go live with the field app

The field app (Expo, `mobile/`) is built with Expo's build service (EAS), not by the deploy workflow. The build steps are in [mobile/RELEASE.md](../../mobile/RELEASE.md). This checklist covers what has to be in place in Azure and Expo before people install it.

1. **Expo account.** Create one at expo.dev. It's free for occasional builds, and paid plans add faster build queues.
2. **Link the project.** Run `cd mobile`, then `npx.cmd eas-cli login`, then `npx.cmd eas-cli init`. This adds the project ID that push notifications need.
3. **App ID.** Replace the placeholder `app.inventra.field` in `app.json` (`ios.bundleIdentifier` and `android.package`) with a reversed domain you own. The stores never let it change after the first upload.
4. **Real addresses in `eas.json`.** For the `preview` and `production` profiles:
   - `EXPO_PUBLIC_API_URL` is the gateway's address, which is in the deploy workflow's summary.
   - `EXPO_PUBLIC_AUTH_ISSUER` is the client tenant's issuer, the same value as `INVENTRA_TENANT_AUTHORITY`.

   In Entra, the "Inventra Field App" registration must allow `inventra://auth/callback` ([identity.md](identity.md), step 6).
5. **Android push (FCM).** In the Firebase console, create a project, add an Android app with the app ID from step 3, and create a service account key (FCM V1). Upload it with `npx.cmd eas-cli credentials` (Android → Google Service Account → FCM V1).
6. **iOS push (only if you ship to iPhones).** This needs an Apple Developer account. `eas build` offers to create the push key for you.
7. **Optional: Expo access token.** If you turn on "enhanced push security" for the Expo project, create an access token at expo.dev, then store it as the GitHub **secret** `EXPO_ACCESS_TOKEN`:

   ```powershell
   gh secret set EXPO_ACCESS_TOKEN --repo $repo
   ```

   `gh` asks for the value, so it never appears on the command line. The next deployment copies it into Key Vault (`expo-access-token`) and gives the Notifications app a reference to it. Updating the GitHub secret rotates it on the following deployment. Without enhanced push security, skip this step.
8. **Switch push on.** Run `gh variable set INVENTRA_PUSH_ENABLED --repo $repo --body true` and deploy. Notifications then sends pushes through `https://exp.host`. Nothing needs opening in the network, because outbound traffic isn't restricted ([infrastructure.md](infrastructure.md#outbound-traffic)).
9. **Build and test.** Build a `preview` APK as described in `mobile/RELEASE.md`, sign in, assign yourself a work order, and check that the push arrives.
