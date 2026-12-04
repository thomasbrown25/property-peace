import test from 'node:test';
import assert from 'node:assert/strict';
import { canRecordManualPayment, manualPaymentAllocation } from './manualPaymentAllocation.mjs';

test('submits rent and advance rent as rent credits and targets deposit and fee receipts explicitly', () => {
  assert.deepEqual(manualPaymentAllocation('rent'), {});
  assert.deepEqual(manualPaymentAllocation('advance'), {});
  assert.deepEqual(manualPaymentAllocation('deposit'), { applyToSecurityDeposit: true });
  assert.deepEqual(manualPaymentAllocation('fee-42'), { feeId: 42 });
});

test('requires an allocation, a valid receipt date and an amount within the selected balance', () => {
  const receipt = { amount: 300, paymentDate: new Date(2026, 11, 4), paymentAllocation: 'deposit' };
  assert.ok(canRecordManualPayment(receipt));
  assert.ok(!canRecordManualPayment({ ...receipt, paymentAllocation: null }));
  assert.ok(!canRecordManualPayment({ ...receipt, paymentDate: new Date('invalid') }));
  assert.ok(!canRecordManualPayment({ ...receipt, amountError: 'Deposit payment exceeds the balance.' }));
});
