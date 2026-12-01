import test from 'node:test';
import assert from 'node:assert/strict';
import { monthlyLedgerLeaseForPeriod, propertyRentChargeState } from './propertyRentChargeState.mjs';

test('uses a settled current-month rent charge as paid evidence when collection records are absent', () => {
  assert.deepEqual(
    propertyRentChargeState([{ id: 11 }], new Map([['11', [{ type: 'Rent', dueDate: '2026-11-01', amount: 1200, remaining: 0 }]]]), '2026-11'),
    { state: 'paid', due: 0, expected: 1200, collected: 1200 }
  );
});

test('uses the authoritative current-month charge balance when rent is partially paid', () => {
  assert.deepEqual(
    propertyRentChargeState([{ id: 11 }], new Map([['11', [{ type: 'Rent', dueDate: '2026-11-01T00:00:00', amount: 1200, remaining: 10 }]]]), '2026-11'),
    { state: 'scheduled', due: 10, expected: 1200, collected: 1190 }
  );
});

test('includes unpaid earlier rent in the balance while progress counts only this month', () => {
  const charges = [
    { type: 'Fee', dueDate: '2026-10-01', amount: 50, remaining: 50 },
    { type: 'Rent', dueDate: '2026-10-01', amount: 1200, remaining: 10 },
    { type: 'Rent', dueDate: '2026-11-01', amount: 1200, remaining: 1200 }
  ];
  assert.deepEqual(propertyRentChargeState([{ id: 11 }], new Map([['11', charges]]), '2026-11'),
    { state: 'scheduled', due: 1210, expected: 1200, collected: 0 });
});

test('does not treat an empty ledger or a future-month charge as paid', () => {
  assert.deepEqual(propertyRentChargeState([{ id: 11 }], new Map([['11', []]]), '2026-11'), { state: 'unavailable', due: null, expected: 0, collected: 0 });
  assert.deepEqual(
    propertyRentChargeState([{ id: 11 }], new Map([['11', [{ type: 'Rent', dueDate: '2026-12-01', remaining: 0 }]]]), '2026-11'),
    { state: 'unavailable', due: null, expected: 0, collected: 0 }
  );
});

test('does not mistake a missing or blank charge balance for a paid charge', () => {
  for (const remaining of [null, undefined, '']) {
    assert.deepEqual(
      propertyRentChargeState([{ id: 11 }], new Map([['11', [{ type: 'Rent', dueDate: '2026-11-01', remaining }]]]), '2026-11'),
      { state: 'unavailable', due: null, expected: 0, collected: 0 }
    );
  }
});

test('allows a full November interval for a first-day monthly lease that ends next February', () => {
  assert.equal(monthlyLedgerLeaseForPeriod({ rentFrequency: 'Monthly', rentDueDay: 1, startDate: '2026-02-01', endDate: '2027-02-01' }, '2026-11'), true);
  assert.equal(monthlyLedgerLeaseForPeriod({ rentFrequency: 'Monthly', rentDueDay: 1, startDate: '2026-11-15', endDate: '2027-11-14' }, '2026-11'), false);
});
