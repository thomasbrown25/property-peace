import { calendarDate } from './successorLease.mjs';

const asDate = (value) => {
  const date = calendarDate(value);
  if (!date) return null;
  const [year, month, day] = date.split('-').map(Number);
  return new Date(year, month - 1, day);
};

const addDays = (date, days) => new Date(date.getFullYear(), date.getMonth(), date.getDate() + days);

const completeCalendarMonths = (start, end) => {
  let months = (end.getFullYear() - start.getFullYear()) * 12 + end.getMonth() - start.getMonth();
  if (end.getDate() < start.getDate()) months -= 1;
  return months;
};

const dayNumber = (date) => Date.UTC(date.getFullYear(), date.getMonth(), date.getDate()) / 86400000;

export function calendarLeaseMonths(startDate, endDate) {
  const start = asDate(startDate);
  const end = asDate(endDate);
  if (!start || !end) return null;

  const exclusiveEnd = addDays(end, 1);
  return Math.max(0, completeCalendarMonths(start, exclusiveEnd));
}

export function getLeaseTermProgress(lease, now = new Date()) {
  const start = asDate(lease?.startDate ?? lease?.StartDate);
  const end = asDate(lease?.endDate ?? lease?.EndDate);
  if (!start || !end) {
    return { current: 0, total: 0, progress: 0, daysLeft: null, overDays: null };
  }

  const storedLength = Number(lease?.leaseLength ?? lease?.LeaseLength);
  const calendarLength = calendarLeaseMonths(start, end);
  const total = Math.max(1, Number.isInteger(storedLength) && storedLength > 0 ? storedLength : 0, calendarLength ?? 0);
  const today = asDate(now);
  const totalDays = Math.max(1, dayNumber(end) - dayNumber(start));
  const elapsedDays = today ? dayNumber(today) - dayNumber(start) : 0;
  const elapsedMonths = today ? completeCalendarMonths(start, today) : 0;
  const current = Math.min(total, Math.max(0, elapsedMonths + 1));
  const daysLeft = Math.ceil((dayNumber(end) - (today ? dayNumber(today) : dayNumber(start))));

  return {
    current,
    total,
    progress: Math.min(100, Math.max(0, (elapsedDays / totalDays) * 100)),
    daysLeft: Math.max(0, daysLeft),
    overDays: daysLeft < 0 ? Math.abs(daysLeft) : null
  };
}
