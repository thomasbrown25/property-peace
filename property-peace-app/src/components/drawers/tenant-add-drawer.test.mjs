import test from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import * as Yup from 'yup';

const source = readFileSync(new URL('./TenantAddDrawer.jsx', import.meta.url), 'utf8');
const schemaSource = source.slice(source.indexOf('const TenantSchema ='), source.indexOf('const buildInitialValues ='));
const schema = new Function('Yup', `${schemaSource}return TenantSchema;`)(Yup);
const tenant = { firstname: 'Terry', lastname: 'Tenant' };

test('missing contact details attach a readable error to the affected email field', async () => {
  await assert.rejects(schema.validate({ tenants: [tenant] }), { path: 'tenants[0].email' });
});

test('adding tenants keeps the same initial form and row identity across renders', () => {
  assert.match(source, /const \[initialValues\] = useState\(buildInitialValues\)/);
  assert.match(source, /useFormik\(\{\s*initialValues,/);
  assert.doesNotMatch(source, /enableReinitialize:\s*true/);
  assert.match(source, /resetForm\(\);\s*drawer\.closeTenantAddDrawer\(\)/);
});

test('property/unit is optional, after email, and selected independently for each tenant', () => {
  assert.match(source, /value=\{propertyUnitOptions\.find\(\(option\) => option\.id === tenant\.propertyUnitId\)/);
  assert.match(source, /setFieldValue\(`tenants\.\$\{index\}\.propertyUnitId`, option\?\.id \?\? null\)/);
  assert.match(source, /Property \/ Unit \(optional\)/);
  assert.ok(source.indexOf('label="Email"') < source.indexOf('Property / Unit (optional)'));
  assert.doesNotMatch(source, /Please select a property before adding tenants|!getPropertyId\(selectedProperty\)/);
  assert.match(source, /PropertyId: getPropertyId\(chosenOption\?\.property\)/);
  assert.match(source, /UnitId: getUnitId\(chosenOption\?\.unit\)/);
  assert.match(source, /LeaseId: selectedLease\?\.id \?\? selectedLease\?\.Id \?\? null/);
});

test('tenant sections are unboxed, repeatable, and only create tenant records', () => {
  assert.doesNotMatch(source, /<Card\b|<CardContent\b|Tenant \$\{index \+ 1\}/);
  assert.match(source, /arrayHelpers\.push\(\{[^}]*propertyUnitId: null/);
  assert.doesNotMatch(source, /accountCreationMethod|createAccount|password|tenantInviteAPI|\/api\/user\/register/);
  assert.match(source, /dispatch\(addOrUpdateTenant\(tenantPayload\)\)/);
  assert.match(source, /disabled=\{isSubmitting \|\| values\.tenants\.length === 0\}/);
});

test('a tenant can be added with just email or phone and an entered email must be valid', async () => {
  await assert.doesNotReject(schema.validate({ tenants: [{ ...tenant, phoneNumber: '555-0123' }] }));
  await assert.doesNotReject(schema.validate({ tenants: [{ ...tenant, email: 'terry@example.com' }] }));
  await assert.rejects(schema.validate({ tenants: [{ ...tenant, email: 'invalid', phoneNumber: '555-0123' }] }), {
    path: 'tenants[0].email'
  });
});

test('tenant creation selects an available lease for a chosen unit and avoids duplicate retry saves', () => {
  assert.match(source, /availableLeasesForUnit/);
  assert.match(source, /LeaseId: selectedLease\?\.id \?\? selectedLease\?\.Id \?\? null/);
  assert.match(source, /savedTenantRowsRef/);
  assert.match(source, /if \(savedTenantRowsRef\.current\.has\(tenantKey\)\) continue;/);
  assert.doesNotMatch(source, /response\?\.success/);
  assert.match(source, /Select a lease for the chosen unit/);
  assert.doesNotMatch(source, /No lease selected/);
  assert.match(source, /await refetchTenants\(\)/);
});
