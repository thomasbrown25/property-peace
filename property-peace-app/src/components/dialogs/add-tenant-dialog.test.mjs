import test from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';

const source = readFileSync(new URL('./AddTenantDialog.jsx', import.meta.url), 'utf8');

test('the add tenant dialog only saves contact details and the selected relationship', () => {
  assert.doesNotMatch(source, /sendInvite|tenantInviteAPI|Invite to Tenant Portal|CheckCircleOutlined/);
  assert.doesNotMatch(source, /\/api\/user\/register|password|UserId/);
  assert.match(source, /axiosServices\.post\('\/api\/tenant', tenantPayload\)/);
  assert.match(source, /UnitId: unitId \|\| null/);
  assert.match(source, /LeaseId: leaseId \|\| null/);
  assert.doesNotMatch(source, /dispatch\(getAllTenants\(\)\)/);
  assert.match(source, /Add Tenant/);
  assert.match(source, /Adding\.\.\./);
});

test('the add tenant dialog requires either a valid email or a phone number', () => {
  assert.match(source, /Please provide an email address or phone number/);
  assert.match(source, /Please enter a valid email address/);
  assert.match(source, /You can send a portal invite after adding the tenant/);
});
