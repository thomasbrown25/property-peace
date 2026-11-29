import test from 'node:test';
import assert from 'node:assert/strict';
import { readFile } from 'node:fs/promises';

const source = async (path) => readFile(new URL(path, import.meta.url), 'utf8');

function expectBareFiltersBeforeTable(page, filterId, tableId, searchPlaceholder) {
  const filterMarker = `data-testid="${filterId}"`;
  const tableMarker = `data-testid="${tableId}"`;
  const filterStart = page.indexOf(filterMarker);
  const tableStart = page.indexOf(tableMarker);
  let searchStart = page.indexOf(`placeholder="${searchPlaceholder}"`);
  if (searchStart === -1) searchStart = page.indexOf(`searchPlaceholder="${searchPlaceholder}"`);

  assert.notEqual(filterStart, -1, `${filterId} marker is missing`);
  assert.notEqual(tableStart, -1, `${tableId} marker is missing`);
  assert.notEqual(searchStart, -1, `${filterId} search is missing`);
  assert.ok(filterStart < searchStart, `${filterId} must own its search input`);
  assert.ok(searchStart < tableStart, `${filterId} must sit outside and before ${tableId}`);

  const filterOpeningTag = page.slice(filterStart, page.indexOf('>', filterStart));
  assert.doesNotMatch(filterOpeningTag, /bgcolor|border|boxShadow/);
}

test('leases header actions swap between leases and agreements', async () => {
  const [leases, header] = await Promise.all([
    source('../pages/landlord/leases.jsx'),
    source('../sections/landlord/leases/LeasesHeader.jsx')
  ]);

  assert.match(header, /function LeasesHeader\(\{ actions \}\)/);
  assert.match(header, /actions=\{actions\}/);
  assert.match(leases, /activeTab === 1[\s\S]*New agreement/);
  assert.match(leases, /Create lease/);
  assert.doesNotMatch(leases, /<TenantsContent|<TabPanel[^>]*index=\{2\}/);
});

test('tenant controls are bare and tenant actions are no longer embedded above the table', async () => {
  const tenants = await source('../sections/landlord/tenants/TenantsContent.jsx');

  expectBareFiltersBeforeTable(
    tenants,
    'tenant-filters',
    'tenant-table',
    'Search tenants, contact details, or properties'
  );
  assert.doesNotMatch(tenants, /\{embedded && \([\s\S]{0,700}<TenantCsvImportButton/);
  assert.match(tenants, /placeholder="Search tenants, contact details, or properties"[\s\S]{0,400}bgcolor: 'background\.paper'/);
  assert.equal((tenants.match(/borderRadius: 1\.75, bgcolor: 'background\.paper'/g) || []).length, 6);
});

test('listing controls use the shared field surface on a bare toolbar above the table', async () => {
  const listings = await source('../pages/landlord/listings.jsx');

  expectBareFiltersBeforeTable(
    listings,
    'listing-filters',
    'listing-table',
    'Search listings, addresses, units, or listing numbers'
  );
  assert.match(listings, /data-testid="listing-filters"[^>]*'& \.MuiOutlinedInput-root': filterControlSx/);
  assert.match(listings, /getFilterToolbarGridSx\(\[126, 160, 156, 158\]\)[\s\S]*?<OutlinedInput[\s\S]*?sx=\{filterToolbarSearchSx\}/);
});

test('application controls use the shared field surface on a bare toolbar above the table', async () => {
  const applications = await source('../pages/landlord/applications.jsx');

  expectBareFiltersBeforeTable(
    applications,
    'application-filters',
    'application-table',
    'Search applicants, email, property, or unit'
  );
  assert.match(applications, /data-testid="application-filters"[^>]*'& \.MuiOutlinedInput-root': filterControlSx/);
  assert.match(applications, /getFilterToolbarGridSx\(\[180, 150, 160, 170\]\)[\s\S]*?<OutlinedInput[\s\S]*?sx=\{filterToolbarSearchSx\}/);
  assert.doesNotMatch(applications, /\{hideHeader && scopedApplications\.length > 0 && \([\s\S]{0,500}New application/);
});

test('Listings and Applications share the Properties table styles and align headers with rows', async () => {
  for (const [pageName, tableName] of [['listings', 'listing'], ['applications', 'application']]) {
    const page = await source(`../pages/landlord/${pageName}.jsx`);
    const columns = `${tableName.toUpperCase()}_TABLE_COLUMNS`;

    assert.match(page, /const tableStyles = getManagementGridTableStyles\(theme\)/);
    assert.match(page, new RegExp(`data-testid="${tableName}-table"[^>]*sx=\\{tableStyles.container\\}`));
    assert.match(page, new RegExp(`\\.\\.\\.tableStyles.header, gridTemplateColumns: ${columns}`));
    assert.match(page, new RegExp(`\\.\\.\\.rowSx,[\\s\\S]*?md: 'grid'[\\s\\S]*?gridTemplateColumns: ${columns}`));
    assert.match(page, /sx=\{tableStyles.heading\}/);
    assert.match(page, /rowSx=\{tableStyles.row\}/);
  }
});

test('Notifications uses the shared search and filter layout above its list', async () => {
  const notifications = await source('../pages/landlord/notifications.jsx');
  const start = notifications.indexOf('data-testid="notification-filters"');
  const end = notifications.indexOf('{/* Notification list */}', start);

  assert.ok(start >= 0 && end > start);
  const toolbar = notifications.slice(start, end);
  assert.match(toolbar, /'& \.MuiOutlinedInput-root': filterControlSx/);
  assert.match(toolbar, /<Box sx=\{getFilterToolbarGridSx\(/);
  assert.match(toolbar, /placeholder="Search notifications"[\s\S]*?sx=\{filterToolbarSearchSx\}/);
  assert.match(toolbar, /<PropertySelect[\s\S]*?value=\{filterType\}[\s\S]*?value=\{dateFrom\}[\s\S]*?value=\{dateTo\}/);
  assert.match(toolbar, /onClick=\{resetFilters\}/);
});

test('Documents uses the Properties toolbar and table styles while keeping its document filters', async () => {
  const documents = await source('../pages/landlord/documents.jsx');
  expectBareFiltersBeforeTable(documents, 'documents-filters', 'documents-table', 'Search documents');
  assert.match(documents, /getFilterToolbarGridSx\([^)]+\)[\s\S]*?sx=\{filterToolbarSearchSx\}/);
  assert.match(documents, /<PropertySelect[\s\S]*?<UnitSelect[\s\S]*?value=\{categoryFilter\}[\s\S]*?value=\{timespanFilter\?\.timespan/);
  assert.match(documents, /getManagementGridTableStyles\(theme\)/);
  assert.match(documents, /data-testid="documents-table"[\s\S]*?\.\.\.tableStyles.container/);
  assert.match(documents, /<TableRow key=\{file\.id\} sx=\{tableStyles\.row\}/);
});

test('Notifications, Finances, and Leases share the Listings & Applications tab styling', async () => {
  const pages = ['notifications', 'finances', 'leases', 'listings'];
  const sources = await Promise.all(pages.map((page) => source(`../pages/landlord/${page}.jsx`)));

  for (const [index, page] of sources.entries()) {
    assert.match(page, /sx=\{recordTabsSx\}>\s*<Tabs\s+value=\{(?:activeTab|filterReadStatus)\}/, pages[index]);
  }
});

test('Notifications shares the Properties table styles while retaining compact rows', async () => {
  const notifications = await source('../pages/landlord/notifications.jsx');
  const list = notifications.slice(notifications.indexOf('data-testid="notification-list"'));

  assert.match(notifications, /const tableStyles = getManagementGridTableStyles\(theme\)/);
  assert.match(list, /data-testid="notification-list" sx=\{tableStyles.container\}/);
  assert.match(list, /\.\.\.tableStyles.header, display: 'block'/);
  assert.match(list, /sx=\{tableStyles.heading\}>\{group.label\}/);
  assert.match(list, /\.\.\.tableStyles.row,[\s\S]*?py: 0\.875/);
  assert.doesNotMatch(list, /<Avatar\b|<Divider\b/);
});

test('Notifications paginates the filtered date-ordered list and resets the page when filters change', async () => {
  const notifications = await source('../pages/landlord/notifications.jsx');
  const list = notifications.slice(notifications.indexOf('data-testid="notification-list"'));

  assert.match(notifications, /const PAGE_SIZE = 10;/);
  assert.match(notifications, /setPage\(0\);\s*\}, \[searchQuery, filterType, filterReadStatus, selectedPropertyId, dateFrom, dateTo\]\)/);
  assert.match(notifications, /groupNotifications\(filteredNotifications\)\.flatMap[\s\S]*?paginateRows\(orderedNotifications, page, PAGE_SIZE\)/);
  assert.match(notifications, /const groupedNotifications = groupNotifications\(visibleNotifications\)/);
  assert.match(list, /\{pageCount > 1 && \([\s\S]*?Showing \{start\}–\{end\} of \{filteredNotifications.length\}/);
  assert.match(list, /<Pagination count=\{pageCount\} page=\{visiblePage \+ 1\}/);
});

test('core management controls are bare and separate from their result surfaces', async () => {
  const pages = await Promise.all([
    source('../pages/landlord/maintenances.jsx'),
    source('../pages/landlord/properties.jsx'),
    source('../pages/landlord/vendors.jsx'),
    source('../pages/landlord/team.jsx'),
    source('../pages/landlord/announcements.jsx')
  ]);
  const expectations = [
    ['maintenance-filters', 'maintenance-table', 'Search maintenance requests'],
    ['property-filters', 'property-table', 'Search properties, addresses, or units'],
    ['vendor-filters', 'vendor-table', 'Search vendors, categories, contact details, or location'],
    ['team-filters', 'team-table', 'Search team members, emails, or roles'],
    ['announcement-filters', 'announcement-table', 'Search title, message, sender, or organization']
  ];

  expectations.forEach(([filterId, tableId, placeholder], index) => {
    expectBareFiltersBeforeTable(pages[index], filterId, tableId, placeholder);
  });

  assert.match(pages[0], /color="primary"[\s\S]{0,300}sx=\{creationActionSx\}>New request/);
  assert.match(pages[1], /PropertyCsvImportButton[\s\S]{0,180}managementPageHeaderActionSx/);
});

test('maintenance uses a transparent header without breadcrumbs and shares the property list table styles', async () => {
  const [maintenance, properties] = await Promise.all([
    source('../pages/landlord/maintenances.jsx'),
    source('../pages/landlord/properties.jsx')
  ]);

  assert.match(maintenance, /component="header"[\s\S]*?bgcolor: 'transparent'[\s\S]*?variant="h3"/);
  assert.doesNotMatch(maintenance, /PageBreadcrumbs/);
  for (const page of [maintenance, properties]) {
    assert.match(page, /const tableStyles = getManagementGridTableStyles\(theme\)/);
    assert.match(page, /data-testid="(?:property|maintenance)-table" sx=\{tableStyles.container\}/);
    assert.match(page, /sx=\{\{ \.\.\.tableStyles.header, gridTemplateColumns:/);
    assert.match(page, /sx=\{tableStyles.heading\}/);
    assert.match(page, /rowSx=\{tableStyles.row\}/);
  }
});

test('finance tab controls are bare and separate from finance result surfaces', async () => {
  const tabs = await Promise.all([
    source('../sections/landlord/finances/ActivityTab.jsx'),
    source('../sections/landlord/finances/ExpensesTab.jsx'),
    source('../sections/landlord/finances/PaymentsTab.jsx'),
    source('../sections/landlord/finances/UpcomingTab.jsx')
  ]);
  const expectations = [
    ['finance-activity-filters', 'finance-activity-table', 'Search description, source, account, property, or reference'],
    ['finance-expense-filters', 'finance-expense-table', 'Search name, vendor, category, or property'],
    ['finance-payment-filters', 'finance-payment-table', 'Search tenant, reference, property, unit, or method'],
    ['finance-upcoming-filters', 'finance-upcoming-table', 'Search name, vendor, category, or property']
  ];

  expectations.forEach(([filterId, tableId, placeholder], index) => {
    expectBareFiltersBeforeTable(tabs[index], filterId, tableId, placeholder);
  });
});

test('Finances and Leases use the Properties search and filter styles', async () => {
  const [finances, transactions, stripe, leases] = await Promise.all([
    source('../pages/landlord/finances.jsx'),
    source('../components/filters/TransactionFilterToolbar.jsx'),
    source('../sections/landlord/payments/OnlinePaymentTransactions.jsx'),
    source('../pages/landlord/leases.jsx')
  ]);

  assert.match(finances, /data-testid="finance-scope-filters"[\s\S]*?getFilterToolbarGridSx/);
  for (const toolbar of [transactions, stripe, leases]) {
    assert.match(toolbar, /getFilterToolbarGridSx\([\s\S]*?<OutlinedInput[\s\S]*?\.\.\.filterControlSx, \.\.\.filterToolbarSearchSx/);
  }
  assert.match(transactions, /<Popover[\s\S]*?<AdvancedFilterFields filters=\{filters\}[\s\S]*?<Drawer[\s\S]*?<AdvancedFilterFields filters=\{filters\}/);
  assert.match(leases, /data-testid="lease-agreement-filters"[\s\S]*?fullWidth[\s\S]*?sx=\{filterControlSx\}/);
});

test('tax center expense controls are bare and separate from the expense table', async () => {
  const taxCenter = await source('../pages/landlord/reports/tax.jsx');

  expectBareFiltersBeforeTable(
    taxCenter,
    'tax-expense-filters',
    'tax-expense-table',
    'Search description, vendor, category…'
  );
});
