import { test } from 'node:test';
import assert from 'node:assert/strict';
import { landlordPrimaryLinks, landlordMoreLinks, activeLandlordPrimaryLink } from './landlordPrimaryNavigation.js';

test('outer navigation presents the requested primary destinations in order', () => {
  assert.deepEqual(landlordPrimaryLinks, [
    { label: 'Dashboard', to: '/landlord/dashboard' },
    { label: 'Messages', to: '/landlord/chat' },
    { label: 'Properties', to: '/landlord/properties' },
    { label: 'Payments', to: '/landlord/finances?tab=payments' },
    { label: 'Maintenance', to: '/landlord/maintenances' },
  ]);
  for (const label of ['Wren AI', 'Tenants', 'Leases', 'Documents', 'Calendar', 'Listings', 'Bookings', 'Reports', 'Settings', 'Help']) {
    assert.ok(landlordMoreLinks.some((link) => link.label === label));
  }
});

test('selects the correct primary section for list pages, details, and secondary tools', () => {
  for (const [path, expected] of [
    ['/landlord', 'Dashboard'], ['/landlord/dashboard', 'Dashboard'], ['/landlord/chat', 'Messages'],
    ['/landlord/properties', 'Properties'], ['/landlord/property/123', 'Properties'], ['/landlord/properties/123', 'Properties'],
    ['/landlord/unit/123', 'Properties'], ['/landlord/tenants/12', 'More'],
    ['/landlord/maintenances', 'Maintenance'], ['/landlord/maintenance/12', 'Maintenance'],
    ['/landlord/finances', 'Payments'], ['/landlord/accounting/expenses', 'Payments'],
    ['/landlord/documents', 'More'], ['/landlord/files', 'More'],
    ['/landlord/calendar', 'More'], ['/landlord/listings/123', 'More'],
    ['/landlord/bookings/123', 'More'], ['/landlord/settings', 'More'], ['/admin/dashboard', null]
  ]) assert.equal(activeLandlordPrimaryLink(path), expected, path);
  assert.equal(activeLandlordPrimaryLink('/landlord/dashboard', '?tab=calendar'), 'More');
  assert.equal(activeLandlordPrimaryLink('/landlord/dashboard', '?tab=tasks'), 'Dashboard');
  assert.equal(activeLandlordPrimaryLink('/landlord/leases', '?tab=tenants'), 'More');
  assert.equal(activeLandlordPrimaryLink('/landlord/leases', '?tab=leases'), 'More');
});
