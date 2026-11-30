import { readFileSync } from 'node:fs';
import { test } from 'node:test';
import assert from 'node:assert/strict';

const source = (path) => readFileSync(new URL(path, import.meta.url), 'utf8');

test('admin and landlord drawers remain scoped to their respective portals', () => {
  const layout = source('../layout/Dashboard/index.jsx');
  assert.match(layout, /pathname === '\/admin' \|\| pathname\.startsWith\('\/admin\/'\)/);
  assert.match(layout, /\{isAdminPortal && \(\s*<MainDrawer\b/);
  assert.match(layout, /\{isLandlordPortal && \(\s*<LandlordSidebar\b/);
  assert.match(layout, /import LandlordSidebar, \{ LANDLORD_SIDEBAR_WIDTH \} from '\.\/LandlordNavigationSidebar'/);
});

test('the landlord sidebar presents the five requested primary destinations first', () => {
  const sidebar = source('../layout/Dashboard/LandlordNavigationSidebar.jsx');
  const mainItems = sidebar.match(/const mainItems = \[([\s\S]*?)\];/)?.[1] || '';
  assert.deepEqual(Array.from(mainItems.matchAll(/label: '([^']+)', to: '([^']+)'/g), ([, label, to]) => [label, to]).slice(0, 5), [
    ['Dashboard', '/landlord/dashboard'],
    ['Messages', '/landlord/chat'],
    ['Properties', '/landlord/properties'],
    ['Payments', '/landlord/finances?tab=payments'],
    ['Maintenance', '/landlord/maintenances']
  ]);
  assert.doesNotMatch(sidebar, />\s*More\s*</);
});

test('the landlord sidenav stays expanded on desktop and the shell reserves its width', () => {
  const layout = source('../layout/Dashboard/index.jsx');
  const sidebar = source('../layout/Dashboard/LandlordNavigationSidebar.jsx');
  const header = source('../layout/Dashboard/Header/index.jsx');
  assert.match(layout, /lg: `calc\(100% - \$\{LANDLORD_SIDEBAR_WIDTH\}px\)`/);
  assert.match(sidebar, /width: \{ xs: mobileSidebarWidth, lg: LANDLORD_SIDEBAR_WIDTH \}/);
  assert.match(sidebar, /height: '100dvh'/);
  assert.doesNotMatch(layout + header + sidebar, /landlordDesktopMenuOpen|onLandlordMenuToggle|Collapse landlord navigation/);
});

test('desktop and mobile use the same app navigation hierarchy', () => {
  const sidebar = source('../layout/Dashboard/LandlordNavigationSidebar.jsx');
  assert.match(sidebar, /variant=\{desktop \? 'permanent' : 'temporary'\}\s+open=\{desktop \|\| mobileOpen\}\s+onClose=\{onMobileClose\}/);
  assert.match(sidebar, /PaperProps=\{\{ id: 'landlord-navigation' \}\}/);
  assert.match(sidebar, /const mainItems = \[[\s\S]*?label: 'Checklists', to: '\/landlord\/checklists'[\s\S]*?\];/);
  assert.match(sidebar, /component=\{Link\}[\s\S]*?aria-current=\{active \? 'page' : undefined\}/);
});

test('the landlord shell replaces the header with the logo and utilities in the sidenav', () => {
  const layout = source('../layout/Dashboard/index.jsx');
  const sidebar = source('../layout/Dashboard/LandlordNavigationSidebar.jsx');
  assert.match(layout, /\{!isLandlordPortal && \(\s*<Header\b/);
  assert.match(sidebar, /to="\/landlord\/dashboard"\s+aria-label="Property Peace home"[\s\S]*?src=\{landlordLogo\}[\s\S]*?\{mainItems\.map/);
  assert.match(sidebar, /label: 'Settings'[^\n]+\n\s*\{ label: 'Notifications', to: '\/landlord\/notifications'/);
  assert.match(sidebar, /placement: desktop \? 'right-end' : 'top'/);
  assert.match(sidebar, /if \(item\.preview\)[\s\S]*?<NotificationDropdown[\s\S]*?sidebar=\{\{ to: item\.to, active, rowSx: navRowSx, onNavigate, popperProps: actionPopperProps \}\}/);
  assert.match(sidebar, /aria-label="Landlord shortcuts"[\s\S]*?<Profile sidebar\b[^>]*\/>/);
  assert.doesNotMatch(sidebar, /<(?:MobileSearch|Message|Notification)\b/);

  const profile = source('../layout/Dashboard/Header/HeaderContent/Profile/index.jsx');
  assert.match(profile, /displayName = \[firstName, lastName\]/);
  assert.match(profile, /<Stack direction="row"[^>]*>\s*<Avatar[\s\S]*?<Typography[\s\S]*?\{accountName\}/);
  assert.match(profile, /\{!sidebar && \(\s*<>[\s\S]*?primary="Settings"[\s\S]*?primary="Support"[\s\S]*?<\/>(?:\s*)\)\}/);
});

test('the former property and conversation rail is scoped to the Wren page', () => {
  const layout = source('../layout/Dashboard/index.jsx');
  const wren = source('../pages/landlord/ai-center.jsx');
  const workspaceSidebar = source('../layout/Dashboard/LandlordSidebar.jsx');
  assert.doesNotMatch(layout, /from '\.\/LandlordSidebar'/);
  assert.match(wren, /import WrenWorkspaceSidebar from 'layout\/Dashboard\/LandlordSidebar'/);
  assert.match(wren, /<WrenWorkspaceSidebar\s+embedded\s+mobileOpen=\{wrenSidebarOpen\}/);
  assert.match(workspaceSidebar, /if \(embedded\) \{[\s\S]*?component="aside"[\s\S]*?aria-label="Wren chats and properties"/);
  assert.match(workspaceSidebar, /display: \{ xs: 'none', lg: 'flex' \}/);
  assert.match(wren, /aria-label="Open Wren chats and properties"/);
});

test('Wren keeps conversation, property search, and property actions in its page rail', () => {
  const sidebar = source('../layout/Dashboard/LandlordSidebar.jsx');
  for (const token of [
    'useWrenConversations()',
    'primary="New chat"',
    'placeholder="Search properties"',
    'getGeneralConversations(conversations)',
    'getPropertyConversations(conversations, property.id)',
    'recordRecentlyViewedProperty(property.id, user)',
    'drawer.openPaymentAddDrawer',
    'setTaskDraft({ propertyId: property.id })'
  ]) assert.ok(sidebar.includes(token), token);
});

test('tenant top bar still links to support immediately after notifications', () => {
  const content = source('../layout/Dashboard/Header/HeaderContent/index.jsx');
  assert.match(content, /<Notification \/>[\s\S]*?\{tenantPortal && \([\s\S]*?to="\/tenant\/help"[\s\S]*?aria-label="Support"/);
});
