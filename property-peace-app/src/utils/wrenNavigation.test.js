import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import test from 'node:test';
import { mapWrenNavigation, resolveWrenAutoNavigation, safeWrenNavigationRoute } from './wrenNavigation.js';

test('the browser accepts the server page catalog and each property tab route', () => {
  const catalog = readFileSync(new URL('../../../property-peace-api/Services/AICopilotService/AICopilotService.Navigation.cs', import.meta.url), 'utf8');
  const pages = [...catalog.matchAll(/new\("[^"]+", (?:null|"[^"]+"), "[^"]+", "(\/landlord\/[^"]+)", WrenActionTypes\.\w+(?:, "([^"]+)")?\)/g)];
  assert.ok(pages.length > 20);
  for (const [, route, tab] of pages) {
    assert.equal(safeWrenNavigationRoute(route), route);
    if (tab) assert.equal(safeWrenNavigationRoute(`/landlord/property/42?tab=${tab}`), `/landlord/property/42?tab=${tab}`);
  }
});

test('safe Wren navigation accepts only approved landlord destinations', () => {
  const accepted = [
    '/landlord/properties',
    '/landlord/finances',
    '/landlord/maintenances',
    '/landlord/maintenance/42',
    '/landlord/leases',
    '/landlord/leases/42',
    '/landlord/leases/42/activity',
    '/landlord/leases/42/payment-history',
    '/landlord/leases/42/charges',
    '/landlord/leases/42/edit',
    '/landlord/leases/42/settings',
    '/landlord/property/42',
    '/landlord/property/42?tab=maintenances',
    '/landlord/property/42?tab=leases',
    '/landlord/property/42?tab=tenants',
    '/landlord/property/42?tab=payments',
    '/landlord/property/42?tab=checklists',
    '/landlord/property/42?tab=listings',
    '/landlord/property/42?tab=applications',
    '/landlord/property/42?tab=expenses',
    '/landlord/property/42?tab=documents',
    '/landlord/property/42?tab=settings',
    '/landlord/rent-collection',
    '/landlord/finances?tab=payments',
    '/landlord/leases?view=overdue',
    '/landlord/leases?view=overdue&propertyId=101',
    '/landlord/leases?propertyId=101',
    '/landlord/finances?tab=expenses&propertyId=101',
    '/landlord/maintenances?propertyId=101',
    '/landlord/leases?view=renewals',
    '/landlord/leases?view=history',
    '/landlord/leases?view=notStarted',
    '/landlord/leases?view=active',
    '/landlord/leases?tab=tenants',
    '/landlord/tenants',
    '/landlord/leases?tab=agreements',
    '/landlord/tenants/42',
    '/landlord/calendar',
    '/landlord/documents',
    '/landlord/listings',
    '/landlord/listings/42',
    '/landlord/listings/42/edit',
    '/landlord/listings/42/settings',
    '/landlord/listings/42/setup',
    '/landlord/listings/42/setup/terms',
    '/landlord/listings/42/setup/photos',
    '/landlord/listings/42/setup/amenities',
    '/landlord/listings/42/setup/application',
    '/landlord/listings?tab=applications',
    '/landlord/listings?tab=applications&applicationId=42',
    '/landlord/vendors',
    '/landlord/finances?tab=expenses',
    '/landlord/checklists',
    '/landlord/checklists/handoff/42',
    '/landlord/checklists/property/42/checklist/9',
    '/landlord/checklists/property/42/unit/6/checklist/9',
    '/landlord/finances?tab=expenses&expenseId=42',
    '/landlord/announcements',
    '/landlord/chat',
    '/landlord/urgent-messages',
    '/landlord/settings',
    '/landlord/settings?tab=payments',
    '/landlord/dashboard',
    '/landlord/portfolio-summary',
    '/landlord/activity',
    '/landlord/reports',
    '/landlord/reports/occupancy',
    '/landlord/reports/financial',
    '/landlord/accounting/tax-center',
    '/landlord/bookings',
    '/landlord/priorities',
    '/landlord/tools',
    '/landlord/help',
    '/landlord/notifications',
    '/landlord/appearance',
    '/landlord/property-add-workflow',
    '/landlord/leases/builder',
    '/landlord/maintenances/add',
    '/landlord/listings/add',
    '/landlord/expense/add-workflow',
    '/landlord/payments/record'
  ];

  for (const route of accepted) assert.equal(safeWrenNavigationRoute(route), route);
  assert.equal(safeWrenNavigationRoute('/landlord/payments'), '/landlord/finances?tab=payments');
  for (const route of [
    '/landlord/maintenance/0',
    '/landlord/checklists/property/42/unit/0/checklist/9',
    '/landlord/finances?tab=expenses&expenseId=42&propertyId=123',
    '/landlord/maintenance/42?edit=true',
    '/landlord/listings/42/setup/unknown',
    '/landlord/listings/42/edit?next=//evil.example',
    '/landlord/listings?tab=applications&applicationId=1&next=//evil.example',
    '/landlord/leases/42/payment-history?range=year',
    '/landlord/leases?view=overdue&propertyId=101&next=//evil.example',
    '/landlord/leases?view=overdue&propertyId=0',
    '/landlord/leases?view=unsupported&propertyId=101',
    '/landlord/vendors?propertyId=101',
    '/landlord/lease-history',
    '/landlord/property/42?tab=unknown',
    '/landlord/property/42?tab=maintenances&next=//evil.example',
    '/tenant/messages',
    'https://evil.example/landlord/maintenance/42',
    'javascript:alert(1)'
  ]) assert.equal(safeWrenNavigationRoute(route), null);
});

test('renewal navigation preserves the requested day window and optional property scope', () => {
  const route = '/landlord/leases?view=renewals&days=60&propertyId=42';
  assert.equal(safeWrenNavigationRoute(route), route);
  assert.equal(safeWrenNavigationRoute('/landlord/leases?view=renewals&days=1000'), null);
  assert.equal(safeWrenNavigationRoute('/landlord/leases?view=overdue&days=60'), null);
});

test('AI Center keeps replies inline even when they include a property or renewal link', () => {
  const showRequest = { route: '/landlord/maintenance/42', explicit: false };
  assert.equal(resolveWrenAutoNavigation(showRequest, false), showRequest.route);
  assert.equal(resolveWrenAutoNavigation(showRequest, true), null);
  assert.equal(resolveWrenAutoNavigation({ ...showRequest, explicit: 'false' }, true), null);
  assert.equal(resolveWrenAutoNavigation({ ...showRequest, explicit: true }, true), null);
  const renewals = { route: '/landlord/leases?view=renewals&days=60', explicit: true };
  assert.equal(resolveWrenAutoNavigation(renewals, true), null);
  assert.equal(mapWrenNavigation(renewals).route, renewals.route);
  assert.equal(resolveWrenAutoNavigation({ route: '/landlord/property/131', explicit: true }, true), null);
});

test('Wren navigation retains an explicit fresh-route flag only for safe routes', () => {
  assert.deepEqual(mapWrenNavigation({ Route: '/landlord/maintenance/42', Explicit: true }), {
    route: '/landlord/maintenance/42',
    explicit: true
  });
  assert.equal(mapWrenNavigation({ route: 'javascript:alert(1)', explicit: true }), null);
  assert.deepEqual(mapWrenNavigation({ route: '/landlord/leases', explicit: false }), {
    route: '/landlord/leases',
    explicit: false
  });
});
