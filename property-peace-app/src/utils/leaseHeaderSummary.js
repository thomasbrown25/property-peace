import { normalizeRentBalance } from './rentBalance.js';

/** Header rent balance follows the same collection contract as the lease ledger. */
export const getLeaseHeaderBalance = (rentRecord, leaseBalanceDue = 0, isDraftLease = false) => {
  if (isDraftLease) return { amountDue: 0, overdueAmount: 0 };

  if (!rentRecord) {
    const fallback = Number(leaseBalanceDue);
    return { amountDue: Number.isFinite(fallback) ? Math.max(0, fallback) : 0, overdueAmount: 0 };
  }

  const { rentDue, overdueAmount, rentDueIsOverdue } = normalizeRentBalance(rentRecord);
  // The collection API's overdueAmount already includes overdue current-month rent.
  return {
    amountDue: rentDue,
    overdueAmount: Math.min(rentDue, overdueAmount || (rentDueIsOverdue ? rentDue : 0))
  };
};

export function getPropertyRentBalance(propertyId, records = [], unavailable = false) {
  if (unavailable || !Array.isArray(records)) return null;
  return records.filter((record) => String(record?.propertyId ?? record?.PropertyId) === String(propertyId))
    .reduce((total, record) => {
      const { amountDue, overdueAmount } = getLeaseHeaderBalance(record);
      // A legacy response with only the scheduled rent amount cannot establish an accrued balance.
      const accruedBalance = record?.rentDue ?? record?.RentDue
        ?? record?.currentMonthRentDue ?? record?.CurrentMonthRentDue
        ?? record?.amountDueNow ?? record?.AmountDueNow;
      total.overdue += overdueAmount;
      total.inGrace += accruedBalance == null ? 0 : amountDue - overdueAmount;
      return total;
    }, { overdue: 0, inGrace: 0 });
}
