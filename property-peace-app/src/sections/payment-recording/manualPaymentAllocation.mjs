export function manualPaymentAllocation(allocation) {
  if (!allocation || allocation === 'rent' || allocation === 'advance') return {};
  if (allocation === 'deposit') return { applyToSecurityDeposit: true };

  const feeId = Number(/^fee-([1-9]\d*)$/.exec(allocation)?.[1]);
  if (Number.isSafeInteger(feeId)) return { feeId };
  throw new Error('Select where to apply this payment.');
}

export function canRecordManualPayment({ amount, paymentDate, paymentAllocation, amountError }) {
  return Boolean(paymentAllocation && !amountError && Number.isFinite(amount) && amount > 0
    && paymentDate instanceof Date && Number.isFinite(paymentDate.getTime()));
}
