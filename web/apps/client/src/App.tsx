import { useMemo, useState } from 'react';
import { BrowserRouter, Navigate, Route, Routes } from 'react-router';
import { ApiError } from '../../../shared/api/http';
import { AuthGate } from '../../../shared/auth/AuthGate';
import { useAuth } from '../../../shared/auth/AuthProvider';
import { useLoad } from '../../../shared/hooks';
import { useTheme } from '../../../shared/theme/ThemeProvider';
import { Button, Gate, Notice } from '../../../shared/ui';
import { createAccessApi, type AcceptedInvitation, type AccessApi } from './api/access';
import { createAssetApis, type AssetApis } from './api/assets';
import { ApiProvider, AssetApisProvider } from './api/context';
import { createDemoAccessApi } from './api/demo';
import { createDemoBranding } from './api/demoBranding';
import { createDemoAssetApis } from './api/demoAssets';
import { SettingsLayout } from './components/SettingsLayout';
import { Shell } from './components/Shell';
import { forgetJoinToken, JOIN_PATH, takeJoinToken } from './join';
import { MeProvider, effectiveTheme } from './me';
import { inSupportMode, leaveSupport } from './support';
import { AssetDetailPage } from './pages/AssetDetailPage';
import { AssetFormPage } from './pages/AssetFormPage';
import { AssetTypesPage } from './pages/AssetTypesPage';
import { InventoryLayout } from './pages/inventory/common';
import { MovementsPage } from './pages/inventory/MovementsPage';
import { PartDetailPage, PartsPage } from './pages/inventory/PartsPage';
import { PurchaseDetailPage, PurchasesPage } from './pages/inventory/PurchasesPage';
import { StockPage, StoresPage } from './pages/inventory/StoresPage';
import { AuditLogPage } from './pages/AuditLogPage';
import { CompanyProfilePage } from './pages/CompanyProfilePage';
import { ImportPage } from './pages/ImportPage';
import { IntegrationsPage, WebhookDeliveriesPage } from './pages/IntegrationsPage';
import { ReportsPage } from './pages/reports/ReportsPage';
import { DashboardPage } from './pages/DashboardPage';
import { JoinPage } from './pages/JoinPage';
import { SchedulesPage } from './pages/SchedulesPage';
import { WorkOrderDetailPage } from './pages/WorkOrderDetailPage';
import { WorkOrdersPage } from './pages/WorkOrdersPage';
import { RegisterPage } from './pages/RegisterPage';
import { RolesPage } from './pages/RolesPage';
import { SitesPage } from './pages/SitesPage';
import { SupportPassesPage } from './pages/SupportPassesPage';
import { UsersPage } from './pages/UsersPage';

const TITLE = 'Sign in to your workspace';
const JOIN_TITLE = 'Join your company on Inventra';
const isJoin = () => window.location.pathname === JOIN_PATH;

export function App() {
  // Subscribing to the sign-in state makes App render again when sign-in finishes. The callback
  // moves the address from /auth/callback back to /join with history.replaceState, which React
  // doesn't notice on its own; without this, an invitee who just signed in landed in the
  // workspace ("not linked to a company") instead of on the Join step.
  useAuth();
  if (isJoin()) return <JoinRoute />;
  return (
    <AuthGate title={inSupportMode() ? 'Support sign-in' : TITLE}
      signInHint={inSupportMode() ? "You're opening a client's workspace on a support pass. Sign in with your platform staff account." : 'Sign in with the account your company gave you. Platform staff use the admin console instead.'}>
      <SignedIn />
    </AuthGate>
  );
}

function useApiFromEnv(): AccessApi | null {
  const auth = useAuth();
  const apiUrl = import.meta.env.VITE_API_URL as string | undefined;
  return useMemo(() => (apiUrl ? createAccessApi(apiUrl, auth.getAccessToken) : null), [apiUrl, auth.getAccessToken]);
}

const NO_API = <Notice kind="error">The API address is not configured (VITE_API_URL). Start the web app through the AppHost, which sets it.</Notice>;

function SignedIn() {
  const auth = useAuth();
  const api = useApiFromEnv();
  const apiUrl = import.meta.env.VITE_API_URL as string | undefined;
  const assetApis = useMemo(() => (apiUrl ? createAssetApis(apiUrl, auth.getAccessToken) : null), [apiUrl, auth.getAccessToken]);
  if (!api || !assetApis) return <Gate title={TITLE}>{NO_API}</Gate>;
  return <Workspace api={api} assetApis={assetApis} onSignOut={() => { leaveSupport(); void auth.signOut(); }} />;
}

/** /join#<token>: sign in (or create an account) with the invited email, then accept. */
function JoinRoute() {
  const auth = useAuth();
  const api = useApiFromEnv();
  const [token] = useState(takeJoinToken);

  if (!token) {
    return <Gate title={JOIN_TITLE}><Notice kind="error">This invitation link is incomplete. Open the whole link you were sent, or ask your company's Admin for a new one.</Notice></Gate>;
  }
  if (!api) return <Gate title={JOIN_TITLE}>{NO_API}</Gate>;

  const joined = (result: AcceptedInvitation) => {
    forgetJoinToken();
    // The sign-in token must be refreshed so it carries the company.
    if (result.signInAgain) void auth.signIn('/');
    else window.location.assign('/');
  };

  return (
    <AuthGate title={JOIN_TITLE} signInHint="You've been invited to a company workspace. Sign in, or create your account, with the email address the invitation was sent to.">
      <Gate title={JOIN_TITLE}>
        <JoinPage api={api} token={token} onJoined={joined} />
      </Gate>
    </AuthGate>
  );
}

/** `npm run dev:client:demo`: no sign-in, in-memory data. */
export function DemoApp() {
  const [branding] = useState(() => createDemoBranding());
  const [api] = useState(() => createDemoAccessApi({ branding }));
  const [assetApis] = useState(() => createDemoAssetApis({ branding }));
  if (isJoin()) {
    const token = takeJoinToken();
    return (
      <Gate title={JOIN_TITLE}>
        {token ? <JoinPage api={api} token={token} onJoined={() => { forgetJoinToken(); window.location.assign('/'); }} /> : <Notice kind="error">This invitation link is incomplete.</Notice>}
      </Gate>
    );
  }
  return <Workspace api={api} assetApis={assetApis} onSignOut={() => window.location.assign('/')} />;
}

export function Workspace({ api, assetApis, onSignOut }: { api: AccessApi; assetApis: AssetApis; onSignOut: () => void }) {
  const { setMode } = useTheme();
  // The theme saved on the person's profile wins over this browser's, so it follows them between devices; "system" takes the company's default.
  const [me, reload] = useLoad(() => api.me().then((m) => {
    setMode(effectiveTheme(m));
    return m;
  }), [api]);

  if (me.status === 'error') {
    // 403 explains why this person can't use the app (not linked, deactivated, company suspended): show it as written.
    const refused = me.error instanceof ApiError && me.error.status === 403;
    return (
      <Gate title={TITLE}>
        <Notice kind="error">{refused ? me.error.message : `Your profile didn't load: ${me.error.message}`}</Notice>
        <div style={{ display: 'flex', gap: 8 }}>
          {refused ? null : <Button onClick={reload}>Try again</Button>}
          <Button onClick={onSignOut}>Sign out</Button>
        </div>
      </Gate>
    );
  }
  if (!me.data) return <Gate title={TITLE}><p className="muted" style={{ margin: 0 }}>Loading your workspace…</p></Gate>;

  return (
    <ApiProvider api={api}>
      <AssetApisProvider apis={assetApis}>
      <MeProvider me={me.data} refresh={reload}>
        <BrowserRouter>
          <Shell onSignOut={onSignOut}>
            <Routes>
              <Route path="/settings" element={<SettingsLayout />}>
                <Route path="company" element={<CompanyProfilePage />} />
                <Route path="users" element={<UsersPage />} />
                <Route path="roles" element={<RolesPage />} />
                <Route path="sites" element={<SitesPage />} />
                <Route path="support" element={<SupportPassesPage />} />
                <Route path="asset-types" element={<AssetTypesPage />} />
                <Route path="maintenance" element={<SchedulesPage />} />
                <Route path="audit" element={<AuditLogPage />} />
                <Route path="integrations" element={<IntegrationsPage />} />
                <Route path="integrations/webhooks/:id" element={<WebhookDeliveriesPage />} />
                <Route index element={<Navigate to="users" replace />} />
              </Route>
              <Route path="/inventory" element={<InventoryLayout />}>
                <Route path="parts" element={<PartsPage />} />
                <Route path="parts/:id" element={<PartDetailPage />} />
                <Route path="stock" element={<StockPage />} />
                <Route path="movements" element={<MovementsPage />} />
                <Route path="purchases" element={<PurchasesPage />} />
                <Route path="purchases/:id" element={<PurchaseDetailPage />} />
                <Route path="stores" element={<StoresPage />} />
                <Route index element={<Navigate to="parts" replace />} />
              </Route>
              <Route path="/reports" element={<ReportsPage />} />
              <Route path="/dashboard" element={<DashboardPage />} />
              <Route path="/work-orders" element={<WorkOrdersPage />} />
              <Route path="/work-orders/:id" element={<WorkOrderDetailPage />} />
              <Route path="/assets" element={<RegisterPage />} />
              <Route path="/assets/new" element={<AssetFormPage />} />
              <Route path="/assets/import" element={<ImportPage />} />
              <Route path="/assets/:id" element={<AssetDetailPage />} />
              <Route path="/assets/:id/edit" element={<AssetFormPage />} />
              
              <Route path="*" element={<Navigate to="/dashboard" replace />} />
            </Routes>
          </Shell>
        </BrowserRouter>
      </MeProvider>
      </AssetApisProvider>
    </ApiProvider>
  );
}
