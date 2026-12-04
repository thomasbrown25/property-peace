import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { createRequire } from 'node:module';
import test from 'node:test';
import { setupId } from './leaseSetup.mjs';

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

test('lease builder lets landlords select tenants with existing leases', () => {
  const { parse } = createRequire(import.meta.url)('@babel/parser');
  const component = parse(tenantSelector, { sourceType: 'module', plugins: ['jsx'] })
    .program.body.find((node) => node.type === 'ExportDefaultDeclaration').declaration;
  const expression = (name, context) => {
    const node = component.body.body.flatMap((statement) => statement.declarations || [])
      .find((declaration) => declaration.id.name === name).init;
    return Function(...Object.keys(context), `return (${tenantSelector.slice(node.start, node.end)});`)(...Object.values(context));
  };
  const currentTenant = { id: 7, leaseId: 10, leaseStartDate: '2026-01-01', leaseEndDate: '2027-01-01' };
  const scheduledTenant = { Id: 8, LeaseId: 11, LeaseStartDate: '2027-02-01' };
  const newTenant = { id: 9 };
  const availableTenants = expression('availableTenants', {
    useMemo: (get) => get(), setupId, allTenants: [currentTenant, scheduledTenant],
    selectedTenants: [{ Id: 7 }, newTenant]
  });
  assert.deepEqual(availableTenants, [currentTenant, scheduledTenant, newTenant]);

  let selectedTenants;
  const change = expression('handleTenantChange', {
    setupId, availableTenants, onSelectTenants: (tenants) => { selectedTenants = tenants; }
  });
  change({ target: { value: [7, 8] } });
  assert.deepEqual(selectedTenants, [currentTenant, scheduledTenant]);
});
