const finiteNonNegative = (value) => {
  const number = Number(value);
  return Number.isFinite(number) && number > 0 ? number : 0;
};
const finiteMoney = (value) => {
  const number = Number(value);
  return Number.isFinite(number) ? number : 0;
};

export const getOverdueRent = (summary) => {
  const overdue = summary?.overdue ?? summary?.Overdue;
  return overdue == null ? null : finiteNonNegative(overdue);
};

export function getPropertyRentDueDate(propertyId, records = [], unavailable = false) {
  if (propertyId == null || unavailable || !Array.isArray(records)) return null;
  const propertyRecords = records
    .filter((record) => String(record.propertyId ?? record.PropertyId) === String(propertyId))
  // A paid current period can leave DueDate on the period that was just paid.
  // Prefer the ledger's next unpaid date so every landlord surface names the
  // payment the tenant actually owes next.
  const nextDue = propertyRecords
    .map((record) => {
      const period = record.currentBillingPeriod ?? record.CurrentBillingPeriod;
      const hasLedgerDue = period && (Object.hasOwn(period, 'nextUnpaidDueDate') || Object.hasOwn(period, 'NextUnpaidDueDate'));
      // A ledger date (including explicit null) is authoritative for its lease.
      // Only records without billing-period data may fall back to their schedule.
      return hasLedgerDue
        ? period.nextUnpaidDueDate ?? period.NextUnpaidDueDate
        : record.dueDate ?? record.DueDate;
    })
    .map((date) => String(date ?? '').slice(0, 10))
    .filter((date) => /^\d{4}-\d{2}-\d{2}$/.test(date) && !Number.isNaN(Date.parse(`${date}T12:00:00Z`)))
    .sort()[0];
  return nextDue ?? null;
}

const FINALIZED_RENT_STATUSES = new Set(['completed', 'paid']);

const readDate = (item, ...keys) => keys.map((key) => item?.[key]).find(Boolean);
const readAmount = (item) => finiteNonNegative(item?.amount ?? item?.Amount);
const readList = (value) => Array.isArray(value) ? value : [];
const readText = (item, camel, pascal) => item?.[camel] ?? item?.[pascal] ?? '';

const toLocalDateKey = (value) => {
  const date = value instanceof Date ? value : new Date(value || '');
  if (Number.isNaN(date.valueOf())) return null;
  const year = date.getFullYear();
  const month = String(date.getMonth() + 1).padStart(2, '0');
  const day = String(date.getDate()).padStart(2, '0');
  return `${year}-${month}-${day}`;
};

const isFinalizedRentPayment = (payment) => {
  const status = String(payment?.status ?? payment?.Status ?? '').trim().toLowerCase();
  const feeId = payment?.feeId ?? payment?.FeeId;
  const depositId = payment?.depositId ?? payment?.DepositId;
  return FINALIZED_RENT_STATUSES.has(status) && feeId == null && depositId == null;
};

/**
 * Normalizes the dashboard's monthly rent metrics. The API attributes finalized
 * rent credits to the oldest unpaid period first, so collectedThisMonth—not the
 * transaction date or overdue classification—drives current-period progress.
 */
export const normalizeRentCollectionMetrics = (summary = {}) => {
  const expectedRent = finiteNonNegative(summary?.expectedThisMonth ?? summary?.ExpectedThisMonth);
  const income = finiteNonNegative(summary?.collectedThisMonth ?? summary?.CollectedThisMonth);
  const cashReceivedValue = summary?.cashReceivedThisMonth ?? summary?.CashReceivedThisMonth;
  const hasCashReceivedThisMonth = cashReceivedValue != null && Number.isFinite(Number(cashReceivedValue)) && Number(cashReceivedValue) >= 0;
  const cashReceivedThisMonth = finiteMoney(cashReceivedValue);
  const collectedAgainstExpected = Math.min(expectedRent, income);
  const remainingRent = Math.max(0, expectedRent - collectedAgainstExpected);
  const collectionPct = expectedRent > 0 ? Math.min(100, (collectedAgainstExpected / expectedRent) * 100) : 0;

  const currentRentRollValue = summary?.currentRentRoll ?? summary?.CurrentRentRoll;
  const hasCurrentRentRoll = currentRentRollValue != null && Number.isFinite(Number(currentRentRollValue)) && Number(currentRentRollValue) >= 0;
  const currentRentRoll = finiteNonNegative(currentRentRollValue);
  const scheduledRentDelta = expectedRent - currentRentRoll;
  const scheduledRentBreakdown = readList(summary?.scheduledRentBreakdown ?? summary?.ScheduledRentBreakdown).map((row) => ({
    leaseId: readText(row, 'leaseId', 'LeaseId'),
    propertyName: readText(row, 'propertyName', 'PropertyName') || 'Lease',
    unitName: readText(row, 'unitName', 'UnitName'),
    currentRentRoll: finiteNonNegative(readText(row, 'currentRentRoll', 'CurrentRentRoll')),
    scheduledRent: finiteNonNegative(readText(row, 'scheduledRent', 'ScheduledRent'))
  }));
  const cashReceiptBreakdown = readList(summary?.cashReceiptBreakdown ?? summary?.CashReceiptBreakdown).map((row) => ({
    paymentId: readText(row, 'paymentId', 'PaymentId'),
    propertyName: readText(row, 'propertyName', 'PropertyName') || 'Lease',
    paymentDate: readText(row, 'paymentDate', 'PaymentDate'),
    amount: finiteMoney(readText(row, 'amount', 'Amount')),
    appliedToScheduledRent: finiteMoney(readText(row, 'appliedToScheduledRent', 'AppliedToScheduledRent')),
    type: readText(row, 'type', 'Type') || 'Rent'
  }));
  const scheduledRentAllocations = readList(summary?.scheduledRentAllocations ?? summary?.ScheduledRentAllocations).map((row) => ({
    paymentId: readText(row, 'paymentId', 'PaymentId'),
    propertyName: readText(row, 'propertyName', 'PropertyName') || 'Lease',
    paymentDate: readText(row, 'paymentDate', 'PaymentDate'),
    amount: finiteNonNegative(readText(row, 'amount', 'Amount'))
  }));
  const receiptAppliedToScheduledRent = cashReceiptBreakdown
    .reduce((total, receipt) => total + receipt.appliedToScheduledRent, 0);
  const cashAppliedToScheduledRent = cashReceiptBreakdown.length > 0
    ? receiptAppliedToScheduledRent
    : Math.min(cashReceivedThisMonth, income);
  const cashNotAppliedToScheduledRent = cashReceivedThisMonth - cashAppliedToScheduledRent;
  const priorCashAppliedToScheduledRent = income - cashAppliedToScheduledRent;
  const unappliedCashByType = new Map();
  for (const receipt of cashReceiptBreakdown) {
    const amount = receipt.amount - receipt.appliedToScheduledRent;
    if (amount !== 0) unappliedCashByType.set(receipt.type, (unappliedCashByType.get(receipt.type) ?? 0) + amount);
  }
  const itemizedCashNotApplied = [...unappliedCashByType.values()].reduce((total, amount) => total + amount, 0);
  // An older API response may have the headline cash totals without every
  // receipt row. Retain an honest row so the visible breakdown still ties out.
  const unitemizedCashDifference = cashNotAppliedToScheduledRent - itemizedCashNotApplied;
  if (unitemizedCashDifference !== 0) {
    unappliedCashByType.set('Other posted cash', unitemizedCashDifference);
  }
  const cashNotAppliedBreakdown = [...unappliedCashByType.entries()]
    .map(([type, amount]) => ({ type, amount }))
    .sort((left, right) => left.type.localeCompare(right.type));
  const metrics = {
    expectedRent, income, remainingRent, collectionPct, currentRentRoll, hasCurrentRentRoll, scheduledRentDelta,
    scheduledRentBreakdown, cashReceiptBreakdown, scheduledRentAllocations,
    ...(hasCashReceivedThisMonth
      ? {
          cashReceivedThisMonth,
          hasCashReceivedThisMonth: true,
          cashReceiptDelta: cashReceivedThisMonth - income,
          cashAppliedToScheduledRent,
          cashNotAppliedToScheduledRent,
          cashNotAppliedBreakdown,
          priorCashAppliedToScheduledRent
        }
      : {})
  };
  return metrics;
};

export const buildCurrentMonthMoneySeries = ({ payments = [], expenses = [], now = new Date() } = {}) => {
  const today = now instanceof Date ? now : new Date(now);
  if (Number.isNaN(today.valueOf())) return [];

  const firstDay = new Date(today.getFullYear(), today.getMonth(), 1);
  const daily = [];
  const byDate = new Map();

  for (let cursor = new Date(firstDay); cursor <= today; cursor.setDate(cursor.getDate() + 1)) {
    const date = new Date(cursor);
    const key = toLocalDateKey(date);
    const point = {
      label: date.toLocaleDateString('en-US', { month: 'short', day: '2-digit' }),
      income: 0,
      expenses: 0
    };
    daily.push(point);
    byDate.set(key, point);
  }

  payments.filter(isFinalizedRentPayment).forEach((payment) => {
    const key = toLocalDateKey(readDate(payment, 'paymentDate', 'PaymentDate', 'createdAt', 'CreatedAt'));
    if (byDate.has(key)) byDate.get(key).income += readAmount(payment);
  });

  expenses.forEach((expense) => {
    const key = toLocalDateKey(readDate(expense, 'paidDate', 'PaidDate', 'expenseDate', 'ExpenseDate'));
    if (byDate.has(key)) byDate.get(key).expenses += readAmount(expense);
  });

  return daily;
};

export const summarizeCurrentMonthRentIncome = (payments = [], now = new Date()) =>
  buildCurrentMonthMoneySeries({ payments, now }).reduce((sum, point) => sum + point.income, 0);
