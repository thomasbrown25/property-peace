import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import test from 'node:test';

const directory = readFileSync(new URL('./TenantsContent.jsx', import.meta.url), 'utf8');
const editDrawer = readFileSync(new URL('../../../components/drawers/TenantEditDrawer.jsx', import.meta.url), 'utf8');
const tenantDetail = readFileSync(new URL('../../../pages/landlord/tenant.jsx', import.meta.url), 'utf8');
const renterProfile = readFileSync(new URL('../../../pages/landlord/renter-profile.jsx', import.meta.url), 'utf8');
const tenantHook = readFileSync(new URL('../../../hooks/useFetchTenants.js', import.meta.url), 'utf8');

test('tenant directory derives portal status and resend actions from the tenant response', () => {
  assert.match(directory, /pendingInviteId/);
  assert.match(directory, /label="No account yet"/);
  assert.match(directory, /label="Invite pending"/);
  assert.match(directory, /label="Active"/);
  assert.match(directory, /tenantInviteAPI\.resendInvite\(pendingInviteId\)/);
  assert.match(directory, /aria-label=\{`\$\{hasPendingInvite\(tenant\) \? 'Resend' : 'Send'\} invite to \$\{fullName\}`\}/);
  assert.doesNotMatch(directory, /getInvitesByTenantId/);
});

test('editing a tenant saves contact details without coupling it to an invitation', () => {
  assert.doesNotMatch(editDrawer, /Send invitation email to create account/);
  assert.doesNotMatch(editDrawer, /Save & Send Invite/);
  assert.doesNotMatch(editDrawer, /sendInvite/);
});

test('tenant detail resends its current portal invitation and refreshes its status', () => {
  assert.match(tenantDetail, /tenantInviteAPI\.resendInvite\(pendingInviteId\)/);
  assert.match(tenantDetail, /await fetchTenant\(\)/);
  assert.doesNotMatch(tenantDetail, /getInvitesByTenantId/);
});

test('renter profiles show and refresh a send or resend invitation action', () => {
  assert.match(renterProfile, /pendingInviteId/);
  assert.match(renterProfile, /tenantInviteAPI\.resendInvite\(pendingInviteId\)/);
  assert.match(renterProfile, /await fetchRenter\(\)/);
  assert.match(renterProfile, /Resend invite/);
  assert.match(renterProfile, /Invite pending/);
});

test('tenant refresh callers can await the completed directory reload', () => {
  assert.match(tenantHook, /const request = dispatch\(getAllTenants\(\)\);/);
  assert.match(tenantHook, /return request;/);
});
