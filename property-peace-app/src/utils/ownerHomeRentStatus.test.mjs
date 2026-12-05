import test from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { getPropertyOverdueRent, getPropertyRentDueDate } from './ownerHome.js';
import { getPropertyRentBalance } from './leaseHeaderSummary.js';

test('property overdue rent aggregates canonical balances without double-counting current rent', () => {
  assert.equal(getPropertyOverdueRent('1', [
    { propertyId: 1, rentDue: 1500, overdueAmount: 400, currentMonthRentDue: 1100, currentMonthRentIsOverdue: true },
    { PropertyId: 1, RentDue: 800, OverdueAmount: 300 },
    { propertyId: 2, rentDue: 900, overdueAmount: 900 }
  ]), 700);
});

test('overdue status uses the collection fallback and excludes rent that is not yet late', () => {
  assert.equal(getPropertyOverdueRent(1, [{ propertyId: 1, rentDue: 700, rentDueIsOverdue: true }]), 700);
  assert.equal(getPropertyOverdueRent(1, [{ propertyId: 1, rentDue: 700, overdueAmount: 0 }]), 0);
  assert.equal(getPropertyOverdueRent(1, [{ propertyId: 1, rentDue: 0, overdueAmount: 100 }]), 0);
  assert.equal(getPropertyOverdueRent(1, []), 0);
  assert.equal(getPropertyOverdueRent(1, [], true), null);
  assert.equal(getPropertyOverdueRent(1, null), null);
});

test('dashboard reports accrued rent still in grace separately from overdue rent', () => {
  const december = { propertyId: 1, rentDue: 1200, overdueAmount: 0, currentMonthExpected: 1200, currentMonthCollected: 0 };
  assert.deepEqual(getPropertyRentBalance(1, [december]), { overdue: 0, inGrace: 1200 });
  assert.deepEqual(getPropertyRentBalance(1, [{ ...december, overdueAmount: 1200 }]), { overdue: 1200, inGrace: 0 });
  assert.deepEqual(getPropertyRentBalance(1, [
    december,
    { PropertyId: 1, RentDue: 800, OverdueAmount: 500 },
    { PropertyId: 2, RentDue: 900, OverdueAmount: 0 }
  ]), { overdue: 500, inGrace: 1500 });
});

test('dashboard does not treat scheduled or already paid rent as in grace', () => {
  assert.deepEqual(getPropertyRentBalance(1, [
    { propertyId: 1, rentDue: 0, currentMonthExpected: 1200, currentMonthCollected: 0 },
    { propertyId: 1, rentDue: 0, currentMonthExpected: 1200, currentMonthCollected: 1200 },
    { propertyId: 1, rentAmount: 1200 }
  ]), { overdue: 0, inGrace: 0 });
  assert.equal(getPropertyRentBalance(1, [], true), null);
});

test('dashboard next rent due uses the earliest upcoming property date even when an older installment remains unpaid', () => {
  const records = [
    { propertyId: 1, currentMonthRentDue: 500, currentMonthRentDueDate: '2026-11-12T00:00:00', dueDate: '2026-12-12T00:00:00' },
    { PropertyId: 1, CurrentMonthRentDue: 0, DueDate: '2026-12-01T00:00:00' },
    { propertyId: 2, dueDate: '2026-11-01T00:00:00' }
  ];
  assert.equal(getPropertyRentDueDate(1, records), '2026-12-01');
  assert.equal(getPropertyRentDueDate(2, records), '2026-11-01');
  assert.equal(getPropertyRentDueDate(3, records), null);
  assert.equal(getPropertyRentDueDate(1, records, true), null);
});

test('dashboard falls back to scheduled dates only for leases without billing ledger data', () => {
  assert.equal(getPropertyRentDueDate(1, [
    { propertyId: 1, dueDate: '2027-01-01', currentBillingPeriod: { nextUnpaidDueDate: null } },
    { propertyId: 1, dueDate: '2027-02-01' }
  ]), '2027-02-01');
  assert.equal(getPropertyRentDueDate(1, [
    { propertyId: 1, dueDate: '2027-01-01', currentBillingPeriod: { nextUnpaidDueDate: '2027-03-01' } },
    { propertyId: 1, dueDate: '2027-02-01' }
  ]), '2027-02-01');
  assert.equal(getPropertyRentDueDate(1, [
    { propertyId: 1, dueDate: '2027-01-01', currentBillingPeriod: { nextUnpaidDueDate: null } }
  ]), null);
});

test('home places due date after rent status and replaces operations', () => {
  const home = readFileSync(new URL('../sections/landlord/dashboard/OwnerTodayHome.jsx', import.meta.url), 'utf8');
  assert.ok(home.includes("['Property', 'Rent paid', 'Rent status', 'Next rent due']"));
  assert.match(home, /\$\{money\(overdue\)\} overdue/);
  assert.match(home, /getPropertyRentDueDate\(property\.id/);
  assert.doesNotMatch(home, /PropertyOperations/);
  assert.match(home, /Rent data unavailable/);
});

test('dashboard grace-period status uses the shorter label and warning text', () => {
  const home = readFileSync(new URL('../sections/landlord/dashboard/OwnerTodayHome.jsx', import.meta.url), 'utf8');
  assert.match(home, /inGrace > 0 && <Typography[^\n]*palette\.warning\.[^\n]*\$\{graceMoney\.format\(inGrace\)\} grace period/);
});
