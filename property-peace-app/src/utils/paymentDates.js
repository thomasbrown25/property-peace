import { formatCalendarDate } from './leaseDates.js';

export function getFuturePaymentDateWarning(value, today = new Date()) {
  const date = value instanceof Date ? formatCalendarDate(value) : value;
  if (typeof date === 'string' && /^\d{4}-\d{2}-\d{2}$/.test(date) && date > formatCalendarDate(today)) {
    return 'Future date. Check that this is the date you want on the payment record.';
  }
  return undefined;
}
