import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import test from 'node:test';

const source = readFileSync(new URL('./leases.jsx', import.meta.url), 'utf8');
const getTenantDisplaySource = source.match(/^const getTenantDisplay = [\s\S]*?^};/m)?.[0];
assert.ok(getTenantDisplaySource);
const getTenantDisplay = new Function(`${getTenantDisplaySource}\nreturn getTenantDisplay;`)();

test('a lease row shows all explicitly assigned tenants, including a tenant without a current unit', () => {
  const resident = { id: 1, firstname: 'Robin', lastname: 'Tenant', unitId: 20 };
  const second = { id: 2, FirstName: 'Jules', LastName: 'Tenant', unitId: 21 };
  const newTenant = { id: 3, firstname: 'Casey', lastname: 'Tenant' };

  assert.equal(getTenantDisplay({ tenants: [resident], assignedTenants: [resident, second] }), 'Robin Tenant, Jules Tenant');
  assert.equal(getTenantDisplay({ tenants: [], assignedTenants: [newTenant] }), 'Casey Tenant');
});

test('an empty assignment list overrides the unit roster and older responses still display tenant names', () => {
  assert.equal(getTenantDisplay({ tenants: [{ firstname: 'Robin' }], assignedTenants: [] }), 'No tenants added');
  assert.equal(getTenantDisplay({ Tenants: [{ Firstname: 'Robin', Lastname: 'Tenant' }] }), 'Robin Tenant');
  assert.equal(getTenantDisplay({ assignedTenants: null, tenants: [{ firstname: 'Robin', lastname: 'Tenant' }] }), 'Robin Tenant');
  assert.equal(getTenantDisplay({ tenantName: 'Robin Tenant' }), 'Robin Tenant');
  assert.equal(getTenantDisplay({ assignedTenants: [{ id: 1 }] }), 'Unnamed tenant');
});
