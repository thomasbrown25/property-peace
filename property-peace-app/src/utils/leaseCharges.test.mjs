import assert from 'node:assert/strict';
import test from 'node:test';
import { readFile } from 'node:fs/promises';
import * as leaseCharges from './leaseCharges.js';

const { chargePresentation, leaseChargeOptions, readChargesResponse, readLeaseRentBalance, refreshLeaseBalances } = leaseCharges;

const source = (path) => readFile(new URL(path, import.meta.url), 'utf8');

test('charge presentation retains server supplied balances and linked payment activity', () => {
  const charge = { chargeId: 17, type: 'Fee', title: 'Pet fee', dueDate: '2026-11-01', amount: 125, paid: 25, remaining: 100,
    payments: [{ id: 5, amount: 25, status: 'Completed', paymentDate: '2026-10-20' }] };
  assert.deepEqual(chargePresentation(charge), { ...charge, isRent: false, canPay: false, isPooledDeposit: false });
  assert.equal(chargePresentation({ ...charge, type: 'Rent', remaining: 60 }).canPay, true);
  assert.equal(chargePresentation({ ...charge, type: 'Deposit', remaining: 0 }).canPay, false);
});

test('charge response rejects malformed data instead of claiming no charges', () => {
  assert.deepEqual(readChargesResponse({ success: true, data: [] }), []);
  assert.deepEqual(readChargesResponse([{ chargeId: 2 }]), [{ chargeId: 2 }]);
  assert.throws(() => readChargesResponse({ success: false }), /unavailable/i);
});

test('rent balance uses the selected lease’s accrued rent, including a real zero', () => {
  const data = { rentRecords: [
    { leaseId: 11, rentDue: 1425.5, outstanding: 9800 },
    { leaseId: 12, rentDue: 0, outstanding: 3000 }
  ] };
  assert.equal(readLeaseRentBalance({ success: true, data }, '11'), 1425.5);
  assert.equal(readLeaseRentBalance({ success: true, data }, 12), 0);
});

test('absent or invalid rent balance never becomes a paid lease', () => {
  for (const response of [
    { success: false },
    { success: true, data: { rentRecords: [] } },
    { success: true, data: { rentRecords: [{ leaseId: 12, rentDue: 0 }] } },
    { success: true, data: { rentRecords: [{ leaseId: 11, rentDue: null, outstanding: 100 }] } }
  ]) {
    assert.throws(() => readLeaseRentBalance(response, 11), /rent balance.*unavailable/i);
  }
});

test('landlord lease choices honor selected property and unit and exclude draft units', () => {
  const properties = [{ id: 1, name: 'One', units: [{ id: 3, name: 'A', lease: { id: 11 } }, { id: 4 }] },
    { id: 2, name: 'Two', units: [{ id: 5, lease: { id: 12 } }] }];
  assert.deepEqual(leaseChargeOptions(properties, 1, 3).map((option) => option.id), [11]);
  assert.deepEqual(leaseChargeOptions(properties).map((option) => option.id), [11, 12]);
  assert.deepEqual(leaseChargeOptions(properties).map((option) => option.propertyId), [1, 2]);
});

test('tenant charges are read-only while the separate lease-wide rent checkout remains available', async () => {
  const tenant = await source('../pages/tenant/payments.jsx');
  assert.match(tenant, /\/api\/payment\/\$\{leaseId\}\/tenant-charges/);
  assert.doesNotMatch(tenant, /onPayRent=|canPayRent=/);
  assert.match(tenant, /<LeaseChargeList[\s\S]*?onRetry=\{chargeKey \? refreshBalances : undefined\}/);
  assert.match(tenant, /onClick=\{openPaymentForSelectedLease\}[\s\S]*?Make Payment/);
  assert.match(tenant, /useRentPaymentActionReadiness\('Pay'\)/);
});

test('landlord loads selected lease charges without altering existing payment ledger', async () => {
  const landlord = await source('../sections/landlord/finances/PaymentsTab.jsx');
  const finances = await source('../pages/landlord/finances.jsx');
  assert.match(landlord, /\/api\/payment\/\$\{leaseId\}\/charges/);
  assert.match(landlord, /axiosServices\.get\('\/api\/rent-collection',[\s\S]*?params: \{ propertyId, leaseId \}/);
  assert.match(landlord, /<LeaseChargeList[\s\S]*?rentBalance=\{rentError \? null : rentBalance\}[\s\S]*?onRetry=\{refreshBalances\}/);
  assert.match(landlord, /const refreshBalances = balanceScope \? \(\) => refreshLeaseBalances\(/);
  assert.match(landlord, /<PaymentRow/);
  assert.match(finances, /properties=\{properties\}/);
});

test('charge rows keep deposit and rent read-only; tenant fee action is separately gated', async () => {
  const list = await source('../components/payments/LeaseChargeList.jsx');
  assert.doesNotMatch(list, /onPayRent|canPayRent|Pay \{String\(charge\.type/);
  assert.match(list, /onPayFee && charge\.canPayFee/);
  assert.match(list, /Deposits cannot be paid online here/);
  assert.match(list, /charge\.payments/);
  assert.match(list, /charge\.remaining/);
  assert.match(list, /onRetry && <Button[^>]*onClick=\{handleRefresh\}[^>]*>[\s\S]*?Refresh balances/);
  assert.match(list, /Recorded payments update balances when saved\. Online payments update balances automatically once Stripe confirms them\./);
});

test('manual lease balance refresh acknowledges unchanged results and reports failed requests', async () => {
  const [list, landlord, tenant] = await Promise.all([
    source('../components/payments/LeaseChargeList.jsx'), source('../sections/landlord/finances/PaymentsTab.jsx'),
    source('../pages/tenant/payments.jsx')
  ]);

  assert.match(list, /await onRetry\(\)/);
  assert.match(list, /role="status"[\s\S]*?\{refreshStatus\}/);
  assert.match(list, /Balances refreshed\./);
  assert.match(list, /Could not refresh all balances\./);
  assert.match(landlord, /refreshRent\(\(\) => fetchRentBalance/);
  assert.match(landlord, /refreshCharges\(\(\) => fetchLeaseCharges/);
  assert.match(tenant, /refreshLeaseBalances\(\s*fetchPaymentData\(selectedLeaseId\),\s*refreshTenantCharges/);
});

test('refresh waits for both requests even if one fails, and accepts a zero balance', async () => {
  assert.equal(await refreshLeaseBalances(Promise.resolve(0), Promise.resolve([])), true);
  assert.equal(await refreshLeaseBalances(Promise.resolve(false), Promise.resolve([])), false);

  let finishCharges;
  let settled = false;
  const charges = new Promise((resolve) => { finishCharges = resolve; });
  const refresh = refreshLeaseBalances(Promise.reject(new Error('Offline')), charges).then((value) => {
    settled = true;
    return value;
  });
  await new Promise((resolve) => setImmediate(resolve));
  assert.equal(settled, false);
  finishCharges([]);
  assert.equal(await refresh, false);
});

test('pooled deposit is labeled as a combined lease balance, not an individual deposit bill', async () => {
  const list = await source('../components/payments/LeaseChargeList.jsx');
  assert.equal(chargePresentation({ chargeId: 'deposit:pooled:42', type: 'Deposit', title: 'Deposits' }).isPooledDeposit, true);
  assert.equal(chargePresentation({ chargeId: 'deposit:9', type: 'Deposit' }).isPooledDeposit, false);
  assert.match(list, /charge\.isPooledDeposit/);
  assert.match(list, /Combined deposits/);
  assert.match(list, /credited to the combined balance/);
  assert.match(list, /Lease start/);
});

test('lease switches never display charges from the previously selected lease', async () => {
  const tenant = await source('../pages/tenant/payments.jsx');
  const landlord = await source('../sections/landlord/finances/PaymentsTab.jsx');
  assert.match(tenant, /\['tenant-lease-charges', selectedLeaseId, userId\]/);
  assert.match(tenant, /useSWR\(chargeKey, fetchTenantCharges/);
  assert.match(landlord, /const balanceScope = [^\n]*\[organizationId, selectedLease\.id, selectedLease\.propertyId, mutationVersion\]/);
  assert.match(landlord, /const rentKey = balanceScope && \['finances-lease-rent', \.\.\.balanceScope\]/);
  assert.match(landlord, /const chargesKey = balanceScope && \['finances-lease-charges', \.\.\.balanceScope\]/);
  assert.match(landlord, /useSWR\(rentKey, fetchRentBalance/);
  assert.match(landlord, /useSWR\(chargesKey, fetchLeaseCharges/);
});
