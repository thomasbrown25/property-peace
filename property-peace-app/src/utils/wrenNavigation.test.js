import assert from 'node:assert/strict';
import test from 'node:test';
import { mapWrenNavigation, resolveWrenAutoNavigation, safeWrenNavigationRoute } from './wrenNavigation.js';

test('safe Wren navigation accepts only approved landlord destinations', () => {
  const accepted = [
    '/landlord/maintenances',
    '/landlord/maintenance/42',
    '/landlord/leases',
    '/landlord/leases/42',
    '/landlord/leases/42/activity',
    '/landlord/leases/42/payment-history',
    '/landlord/leases/42/charges',
    '/landlord/property/42',
    '/landlord/rent-collection',
    '/landlord/finances?tab=payments',
    '/landlord/leases?view=overdue',
    '/landlord/leases?tab=tenants',
    '/landlord/tenants/42',
    '/landlord/calendar',
    '/landlord/documents',
    '/landlord/listings',
    '/landlord/listings/42',
    '/landlord/listings?tab=applications',
    '/landlord/listings?tab=applications&applicationId=42',
    '/landlord/vendors',
    '/landlord/finances?tab=expenses',
    '/landlord/checklists',
    '/landlord/checklists/handoff/42',
    '/landlord/announcements',
    '/landlord/chat'
  ];

  for (const route of accepted) assert.equal(safeWrenNavigationRoute(route), route);
  assert.equal(safeWrenNavigationRoute('/landlord/payments'), '/landlord/finances?tab=payments');
  for (const route of [
    '/landlord/maintenance/0',
    '/landlord/maintenance/42?edit=true',
    '/landlord/leases/42/edit',
    '/landlord/listings?tab=applications&applicationId=1&next=//evil.example',
    '/landlord/leases/42/payment-history?range=year',
    '/landlord/lease-history',
    '/landlord/property/42?tab=leases',
    '/tenant/messages',
    'https://evil.example/landlord/maintenance/42',
    'javascript:alert(1)'
  ]) assert.equal(safeWrenNavigationRoute(route), null);
});

test('popup opens a requested record while full-page Wren requires an explicit page command', () => {
  const showRequest = { route: '/landlord/maintenance/42', explicit: false };
  assert.equal(resolveWrenAutoNavigation(showRequest, false), showRequest.route);
  assert.equal(resolveWrenAutoNavigation(showRequest, true), null);
  assert.equal(resolveWrenAutoNavigation({ ...showRequest, explicit: 'false' }, true), null);
  assert.equal(resolveWrenAutoNavigation({ ...showRequest, explicit: true }, true), showRequest.route);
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
