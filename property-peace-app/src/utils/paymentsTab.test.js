import assert from 'node:assert/strict';
import test from 'node:test';

import * as paymentsTab from './paymentsTab.js';
import {
  buildPaymentEditPayload,
  buildPaymentCsvRows,
  formatPaymentDate,
  getPaymentDateInputValue,
  getPaymentReference,
  getPaymentType,
  isOnlinePayment,
  maskPaymentMetricsAvailability,
  normalizePaymentStatus,
  selectPaymentsPage
} from './paymentsTab.js';

test('an amount-only edit omits the original payment timestamp', () => {
  const originalDate = '2026-12-04T09:15:27.1234567';
  const values = { amount: '350', paymentDate: '2026-12-04', method: 'Check', reference: '  Rent  ' };

  assert.deepEqual(buildPaymentEditPayload(values, originalDate), {
    amount: 350,
    method: 'Check',
    reference: 'Rent'
  });
});

test('the saved payment replaces its ledger values without losing its scope or tenant details', () => {
  const payment = { Id: 17, PropertyId: 12, UnitId: 3, TenantName: 'Ada Tenant', Amount: 1000,
    PaymentDate: '2026-12-04T09:15:27', Method: 'Check', Reference: 'Old', FeeName: 'Lease fee' };
  const otherPayments = Array.from({ length: 18 }, (_, index) => ({ id: index + 100, propertyId: 12, unitId: 3,
    amount: 1000, paymentDate: '2026-12-01' }));
  const saved = { id: 17, amount: 1005, paymentDate: '2026-12-04T09:15:27', reference: '', tenantName: null, feeName: null };
  const updated = paymentsTab.applySavedPayment([payment, ...otherPayments], saved);
  const result = selectPaymentsPage(updated, { propertyId: 12, unitId: 3, from: '2026-12-01', to: '2027-01-01' });

  assert.equal(result.totalCount, 19);
  assert.equal(paymentsTab.getPaymentAmount(result.visiblePayments[0]), 1005);
  assert.equal(paymentsTab.getPaymentTitle(result.visiblePayments[0]), 'Ada Tenant');
  assert.equal(paymentsTab.getPaymentMethod(result.visiblePayments[0]), 'Check');
  assert.equal(result.visiblePayments[0].FeeName, 'Lease fee');
  assert.equal(paymentsTab.getPaymentReference(result.visiblePayments[0]), 'Rent payment');
  assert.equal(updated[1], otherPayments[0]);
  assert.deepEqual(paymentsTab.applySavedPayment(updated, { id: 999, amount: 50 }), updated);
  assert.equal(paymentsTab.getPaymentType(paymentsTab.applySavedPayment(updated, { id: 17, depositId: 44 })[0]), 'deposit');
});

test('a date edit saves the selected calendar day in UTC regardless of browser timezone', () => {
  const previousTimeZone = process.env.TZ;
  process.env.TZ = 'Pacific/Auckland';
  try {
    const originalDate = '2026-12-01T00:30:00';
    assert.equal(getPaymentDateInputValue(originalDate), '2026-12-01');

    const values = { amount: '350', paymentDate: '2026-12-04', method: 'Check', reference: '' };
    assert.equal(buildPaymentEditPayload(values, originalDate).paymentDate, '2026-12-04T00:00:00.000Z');
  } finally {
    if (previousTimeZone == null) delete process.env.TZ;
    else process.env.TZ = previousTimeZone;
  }
});

test('ledger dates and newest-first sorting preserve the recorded date for offsetless timestamps', () => {
  const previousTimeZone = process.env.TZ;
  process.env.TZ = 'America/New_York';
  try {
    assert.equal(formatPaymentDate('2026-11-07T22:30:00'), 'Nov 7, 2026');
    assert.equal(formatPaymentDate('2026-11-07T22:30:00-05:00'), 'Nov 8, 2026');
    const result = selectPaymentsPage([
      { id: 1, paymentDate: '2026-11-07T22:30:00' },
      { id: 2, paymentDate: '2026-11-08T01:00:00Z' }
    ]);
    assert.deepEqual(result.visiblePayments.map((payment) => payment.id), [2, 1]);
  } finally {
    if (previousTimeZone == null) delete process.env.TZ;
    else process.env.TZ = previousTimeZone;
  }
});

const payments = [
  {
    Id: 1,
    PropertyId: 10,
    PaymentDate: '2026-08-01T00:00:00.000Z',
    Amount: 1200,
    Status: 'Paid',
    TenantName: 'Ada Tenant',
    PropertyName: 'Maple House',
    UnitName: '1A',
    Reference: 'August rent - Amount: $1,200.00',
    StripePaymentIntentId: 'pi_123'
  },
  {
    id: 2,
    propertyId: 10,
    paymentDate: '2026-08-15T12:00:00.000Z',
    amount: 75,
    status: 'failed',
    tenantName: 'Ben Tenant',
    propertyName: 'Maple House',
    unitName: '1B',
    feeId: 8,
    feeName: 'Late fee',
    method: 'Check'
  },
  {
    id: 3,
    propertyId: 20,
    paymentDate: '2026-08-31T23:59:59.999Z',
    amount: 500,
    status: 'disputed',
    propertyName: 'Oak Flats',
    depositId: 4,
    reference: ''
  },
  {
    id: 4,
    propertyId: 10,
    paymentDate: '2026-09-01T00:00:00.000Z',
    amount: 300,
    status: 'processing',
    propertyName: 'Maple House'
  }
];

test('payment normalization preserves legacy status, type, source, and reference semantics', () => {
  assert.deepEqual(
    ['completed', 'Succeeded', 'paid', 'failed', 'disputed', 'canceled', 'cancelled', 'pending'].map((status) => normalizePaymentStatus({ status })),
    ['completed', 'completed', 'completed', 'failed', 'disputed', 'canceled', 'canceled', 'processing']
  );
  assert.equal(getPaymentType(payments[0]), 'rent');
  assert.equal(getPaymentType(payments[1]), 'fee');
  assert.equal(getPaymentType(payments[2]), 'deposit');
  assert.equal(isOnlinePayment(payments[0]), true);
  assert.equal(isOnlinePayment(payments[1]), false);
  assert.equal(getPaymentReference(payments[0]), 'August rent');
  assert.equal(getPaymentReference(payments[1]), 'Late fee');
  assert.equal(getPaymentReference(payments[2]), 'Security deposit');
});

test('payment selection applies property and half-open period scope before client filters', () => {
  const selected = selectPaymentsPage(payments, {
    propertyId: 10,
    from: '2026-08-01T00:00:00.000Z',
    to: '2026-09-01T00:00:00.000Z',
    page: 1,
    pageSize: 10
  });

  assert.equal(selected.unfilteredCount, 2);
  assert.deepEqual(selected.filteredPayments.map((payment) => payment.Id ?? payment.id), [2, 1]);
  assert.equal(selected.filteredPayments.some((payment) => (payment.Id ?? payment.id) === 4), false
  );
});

test('payment request identity, rows, and CSV keep the requested unit across response casing', () => {
  assert.equal(typeof paymentsTab.buildFinancesPaymentRequestScope, 'function');
  assert.deepEqual(paymentsTab.buildFinancesPaymentRequestScope(10, 102), {
    key: '10:102',
    params: { propertyId: 10, unitId: 102 }
  });
  assert.notEqual(paymentsTab.buildFinancesPaymentRequestScope(10, 101).key, paymentsTab.buildFinancesPaymentRequestScope(10, 102).key);

  const selected = selectPaymentsPage(
    [
      { Id: 11, PropertyId: 10, UnitId: 101, PaymentDate: '2026-08-01', Amount: 100 },
      { id: 12, propertyId: 10, unitId: 102, paymentDate: '2026-08-02', amount: 200 },
      { Id: 13, PropertyId: 10, UnitId: 102, PaymentDate: '2026-08-03', Amount: 300 }
    ],
    {
      propertyId: 10,
      unitId: 102,
      from: '2026-08-01T00:00:00.000Z',
      to: '2026-09-01T00:00:00.000Z',
      page: 1,
      pageSize: 10
    }
  );

  assert.deepEqual(
    selected.filteredPayments.map((payment) => payment.Id ?? payment.id),
    [13, 12]
  );
  assert.deepEqual(
    buildPaymentCsvRows(selected.filteredPayments).map((row) => row.Amount),
    [300, 200]
  );
});

test('payment selection retains failed and disputed records while filtering and sorting editable rows', () => {
  const selected = selectPaymentsPage(payments, {
    from: '2026-08-01T00:00:00.000Z',
    to: '2026-09-01T00:00:00.000Z',
    search: 'house',
    type: 'all',
    status: 'attention',
    source: 'manual',
    sort: 'amount-high',
    page: 1,
    pageSize: 10
  });

  assert.deepEqual(selected.filteredPayments.map((payment) => payment.Id ?? payment.id), [2]);

  const allAttention = selectPaymentsPage(payments, {
    from: '2026-08-01T00:00:00.000Z',
    to: '2026-09-01T00:00:00.000Z',
    status: 'attention',
    sort: 'amount-high'
  });
  assert.deepEqual(allAttention.filteredPayments.map((payment) => payment.Id ?? payment.id), [3, 2]);
});

test('payment selection clamps pagination and CSV includes the full filtered sorted result', () => {
  const selected = selectPaymentsPage(payments.slice(0, 3), {
    from: '2026-08-01T00:00:00.000Z',
    to: '2026-09-01T00:00:00.000Z',
    sort: 'amount-low',
    page: 99,
    pageSize: 2
  });

  assert.equal(selected.page, 2);
  assert.deepEqual(selected.visiblePayments.map((payment) => payment.Id ?? payment.id), [1]);
  const csv = buildPaymentCsvRows(selected.filteredPayments);
  assert.equal(csv.length, 3);
  assert.deepEqual(csv.map((row) => row.Amount), [75, 500, 1200]);
  assert.deepEqual(csv.map((row) => row.Status), ['Failed', 'Disputed', 'Completed']);
});

test('payment availability masks only payment-dependent overview metrics and recovers without changing values', () => {
  const overview = {
    cameIn: 2000,
    wentOut: 800,
    recordedNetCashFlow: 1200,
    fieldAvailability: { cameIn: true, wentOut: true, recordedNetCashFlow: true }
  };

  assert.deepEqual(maskPaymentMetricsAvailability(overview, false), {
    ...overview,
    fieldAvailability: { cameIn: false, wentOut: true, recordedNetCashFlow: false }
  });
  assert.equal(maskPaymentMetricsAvailability(overview, true), overview);
});
