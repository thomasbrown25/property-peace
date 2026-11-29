import assert from 'node:assert/strict';
import fs from 'node:fs';
import test from 'node:test';

test('the embedded Leads inbox uses the shared Listings & Applications header', () => {
  const listings = fs.readFileSync(new URL('../pages/landlord/listings.jsx', import.meta.url), 'utf8');
  const leads = fs.readFileSync(new URL('../pages/landlord/leads.jsx', import.meta.url), 'utf8');

  assert.match(listings, /<ManagementPageHeader\s+title="Listings & Applications"/);
  assert.match(listings, /activeTab === 'leads' && <Leads \/>/);
  assert.doesNotMatch(leads, /PageBreadcrumbs|ManagementPageHeader/);
});
