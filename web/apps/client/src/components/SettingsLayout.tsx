import { NavLink, Outlet } from 'react-router';
import { canSee, useMe } from '../me';

/** permission: the item is shown only to people who hold it (or support staff on a pass). */
interface SideItem { label: string; to?: string; comingIn?: string; permission?: string }

export const SETTINGS_NAV: { heading: string; items: SideItem[] }[] = [
  {
    heading: 'Organisation',
    items: [
      { label: 'Company profile', comingIn: 'Company profile and branding arrive in a later release.' },
      { label: 'Users', to: '/settings/users' },
      { label: 'Roles & permissions', to: '/settings/roles' },
      { label: 'Sites', to: '/settings/sites' },
      { label: 'Support access', to: '/settings/support' },
    ],
  },
  {
    heading: 'Configuration',
    items: [
      { label: 'Asset types', to: '/settings/asset-types' },
      { label: 'Maintenance schedules', to: '/settings/maintenance' },
      { label: 'Modules', comingIn: 'Modules arrive in a later release.' },
      { label: 'Integrations', to: '/settings/integrations', permission: 'integrations.manage' },
      { label: 'Audit log', to: '/settings/audit', permission: 'audit.view' },
    ],
  },
];

export function SettingsLayout() {
  const me = useMe();
  return (
    <div className="settings">
      <nav aria-label="Settings" className="settings-nav">
        {SETTINGS_NAV.map((group) => (
          <div key={group.heading} className="settings-group">
            <div className="eyebrow settings-heading">{group.heading}</div>
            {group.items.filter((item) => canSee(me, item.permission)).map((item) =>
              item.to ? (
                <NavLink key={item.label} to={item.to} className={({ isActive }) => `sidelink${isActive ? ' sidelink-on' : ''}`}>{item.label}</NavLink>
              ) : (
                <span key={item.label} className="sidelink sidelink-soon" aria-disabled="true" title={item.comingIn}>
                  {item.label}
                  <span className="soon">Soon</span>
                  <span className="visually-hidden">{item.comingIn}</span>
                </span>
              ),
            )}
          </div>
        ))}
      </nav>
      <main className="settings-main">
        <Outlet />
      </main>
    </div>
  );
}
