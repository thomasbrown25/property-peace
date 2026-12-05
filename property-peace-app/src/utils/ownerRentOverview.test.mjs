import test from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import * as ownerHome from './ownerHome.js';
import * as rentMetrics from './rentCollectionMetrics.js';

test('the property and dashboard use the next unpaid date after the current period is paid', () => {
  const records = [{ propertyId: 155, leaseId: 244, dueDate: '2027-01-01T00:00:00',
    currentBillingPeriod: { nextUnpaidDueDate: '2027-02-01', paidInFull: true } }];
  const propertyHeader = readFileSync(new URL('../sections/landlord/property/PropertyHeader.jsx', import.meta.url), 'utf8');

  assert.equal(ownerHome.getPropertyRentDueDate(155, records), '2027-02-01');
  assert.equal(rentMetrics.getPropertyRentDueDate(155, records), '2027-02-01');
  assert.match(propertyHeader, /getPropertyRentDueDate\(propertyId, rentRecords/);
  assert.doesNotMatch(propertyHeader, /label="Next unpaid rent"/);
});

test('dashboard explicitly reconciles the current rent roll with a prorated scheduled month', () => {
  const overview = ownerHome.getOwnerRentOverview({
    period: '2026-12',
    currentRentRoll: 4200,
    expectedThisMonth: 4529.03,
    collectedThisMonth: 1000,
    cashReceivedThisMonth: 2166,
    overdue: 0
  });
  const view = readFileSync(new URL('../sections/landlord/dashboard/OwnerRentOverview.jsx', import.meta.url), 'utf8');

  assert.equal(overview.currentRentRoll, 4200);
  assert.equal(overview.hasCurrentRentRoll, true);
  assert.equal(overview.expectedRent, 4529.03);
  assert.equal(Number(overview.scheduledRentDelta.toFixed(2)), 329.03);
  assert.equal(overview.cashReceivedThisMonth, 2166);
  assert.equal(overview.cashReceiptDelta, 1166);
  assert.match(view, /rent\.hasCurrentRentRoll && rent\.currentRentRoll !== rent\.expectedRent/);
  assert.match(view, /Current rent roll: \$\{formatCurrency\(rent\.currentRentRoll\)\}\/mo\. This month's scheduled rent is \$\{formatCurrency\(Math\.abs\(rent\.scheduledRentDelta\)\)\}/);
  assert.match(view, /includes proration and leases starting later this month\./);
  assert.match(view, /applied to scheduled rent of/);
  assert.match(view, /Cash received this month:[\s\S]*formatCurrency\(rent\.cashReceivedThisMonth\)/);
  assert.match(view, /Cash received → Applied to this month's scheduled rent → Not applied/);
  assert.match(view, /rent\.cashNotAppliedToScheduledRent/);
  assert.match(view, /rent\.cashNotAppliedBreakdown\.map/);
  assert.match(view, /rent\.priorCashAppliedToScheduledRent !== 0/);
  assert.match(view, /Scheduled-rent progress uses[\s\S]*applied to this month's charges/);
  assert.match(view, /cashReceiptBreakdown/);
  assert.match(view, /scheduledRentAllocations/);
  assert.match(view, /rent\?\.hasCashReceivedThisMonth/);
  assert.match(view, /rent\.currentRentRoll !== rent\.expectedRent/);
  assert.match(view, /Scheduled rent by lease/);
  assert.match(view, /Scheduled rent reconciliation/);
  assert.match(view, /Posted cash receipts/);
  assert.match(view, /Cash and scheduled rent reconciliation/);
  assert.match(view, /Payments and adjustments applied to this month's scheduled rent/);

  const zeroRoll = ownerHome.getOwnerRentOverview({ currentRentRoll: 0, expectedThisMonth: 329.03, collectedThisMonth: 0 });
  assert.equal(zeroRoll.hasCurrentRentRoll, true);
  assert.equal(zeroRoll.scheduledRentDelta, 329.03);

  const cashOnlyMonth = ownerHome.getOwnerRentOverview({ expectedThisMonth: 0, collectedThisMonth: 0, cashReceivedThisMonth: 500 });
  assert.equal(cashOnlyMonth.hasCashReceivedThisMonth, true);
  assert.equal(cashOnlyMonth.cashReceivedThisMonth, 500);

  const olderResponse = ownerHome.getOwnerRentOverview({ expectedThisMonth: 329.03, collectedThisMonth: 0 });
  assert.equal(olderResponse.hasCurrentRentRoll, false);
});

test('the Leases and Dashboard overdue totals use the same collection amount', () => {
  const summary = { expectedThisMonth: 6900, collectedThisMonth: 0, remainingThisMonth: 1200, outstanding: 6900, overdue: 5700 };

  assert.equal(rentMetrics.getOverdueRent(summary), 5700);
  assert.equal(ownerHome.getOwnerRentOverview(summary).overdue, 5700);
  assert.equal(rentMetrics.getOverdueRent({ PropertyId: 17, Overdue: '350' }), 350);
  assert.equal(rentMetrics.getOverdueRent({ overdue: 0 }), 0);
  assert.equal(rentMetrics.getOverdueRent({ outstanding: 6900 }), null);
});

test('a confirmed empty portfolio shows a plain Rent overview message before rendering payment controls', () => {
  const home = readFileSync(new URL('../sections/landlord/dashboard/OwnerTodayHome.jsx', import.meta.url), 'utf8');
  const view = readFileSync(new URL('../sections/landlord/dashboard/OwnerRentOverview.jsx', import.meta.url), 'utf8');
  assert.match(home, /emptyPortfolio=\{propertiesStatus === 'ready' && properties\?\.length === 0\}/);
  const emptyView = view.match(/if \(emptyPortfolio\) \{([\s\S]*?)\n  \}/);
  assert.ok(emptyView);
  assert.match(emptyView[1], /Rent overview[\s\S]*?Add a property to start tracking rent\./);
  assert.doesNotMatch(emptyView[1], /<Button|<RecordPaymentModal|border|periodLabel/);
});

test('Rent Overview opens a centered payment dialog with the drawer form', () => {
  const view = readFileSync(new URL('../sections/landlord/dashboard/OwnerRentOverview.jsx', import.meta.url), 'utf8');
  const modal = readFileSync(new URL('../components/drawers/RecordPaymentModal.jsx', import.meta.url), 'utf8');
  const drawer = readFileSync(new URL('../components/drawers/RecordPaymentDrawer.jsx', import.meta.url), 'utf8');
  const action = view.match(/<Button\b([^\n]*)>\s*Record payment\s*<\/Button>/);

  assert.ok(action, 'Record payment is available from Rent Overview');
  assert.match(action[1], /onClick=\{\(\) => setPaymentOpen\(true\)\}/);
  assert.match(view, /<RecordPaymentModal\s+open=\{paymentOpen\}[\s\S]*?onSuccess=\{notifyFinanceMutation\}/);
  assert.match(modal, /<RecordPaymentOverlay\b[^>]*presentation="modal"/);
  assert.match(drawer, /const Surface = isModal \? Dialog : ThemeAdaptiveDrawer/);
  assert.match(drawer, /<TenantPaymentSelector\b/);
  assert.match(drawer, /<PaymentEntryForm\b/);
});

test('monthly rent remaining includes unpaid scheduled rent and does not add prior arrears', () => {
  const overview = ownerHome.getOwnerRentOverview({
    period: '2026-11',
    propertyId: null,
    expectedThisMonth: 5300,
    collectedThisMonth: 1200,
    remainingThisMonth: 200,
    overdue: 4700
  });

  assert.equal(overview.period, '2026-11');
  assert.equal(overview.expectedRent, 5300);
  assert.equal(overview.income, 1200);
  assert.equal(overview.remainingRent, 4100);
  assert.equal(Math.round(overview.collectionPct), 23);
  assert.equal(overview.overdue, 4700);
});

test('unavailable or property-scoped rent is not displayed as a portfolio total', () => {
  assert.equal(ownerHome.getOwnerRentOverview(null), null);
  assert.equal(ownerHome.getOwnerRentOverview({ propertyId: 7, expectedThisMonth: 1000, collectedThisMonth: 100 }), null);
  assert.equal(ownerHome.getOwnerRentOverview({ expectedThisMonth: 1000 }), null);
});

test('an empty month can still have overdue rent, and older responses can omit the period', () => {
  assert.deepEqual(ownerHome.getOwnerRentOverview({ ExpectedThisMonth: 0, CollectedThisMonth: 0, Overdue: 300 }), {
    expectedRent: 0,
    income: 0,
    remainingRent: 0,
    collectionPct: 0,
    currentRentRoll: 0,
    hasCurrentRentRoll: false,
    scheduledRentDelta: 0,
    scheduledRentBreakdown: [],
    cashReceiptBreakdown: [],
    scheduledRentAllocations: [],
    period: null,
    overdue: 300
  });
});
