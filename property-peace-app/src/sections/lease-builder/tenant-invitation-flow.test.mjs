import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import test from 'node:test';

const tenantSelector = readFileSync(new URL('./TenantSelector.jsx', import.meta.url), 'utf8');
const leaseBuilder = readFileSync(new URL('./LeaseBuilderWizard.jsx', import.meta.url), 'utf8');
const leaseAddTenant = readFileSync(new URL('../../pages/landlord/lease-add-tenant.jsx', import.meta.url), 'utf8');

test('lease tenant creation only saves tenant details', () => {
  assert.doesNotMatch(tenantSelector, /sendInvite/);
  assert.doesNotMatch(tenantSelector, /tenantInviteAPI/);
  assert.doesNotMatch(leaseAddTenant, /newTenantForm\.sendInvite/);
});

test('creating a lease never automatically sends tenant portal invitations', () => {
  assert.doesNotMatch(leaseBuilder, /tenantInviteAPI\.createTenantInvite/);
  assert.match(leaseAddTenant, /Send portal invite/);
});
