import { format, parseISO } from 'date-fns';

export function parseActivityDate(value) {
  if (value == null || value === '') return null;
  const date = typeof value === 'string' ? parseISO(value) : new Date(value);
  return Number.isNaN(date.getTime()) ? null : date;
}

export function groupRecentPropertyActivity(items, now = new Date()) {
  const groups = new Map();
  for (const item of items.slice(0, 10)) {
    const key = format(item.date, 'yyyy-MM-dd');
    if (!groups.has(key)) {
      const label = format(item.date, item.date.getFullYear() === now.getFullYear() ? 'MMM d' : 'MMM d, yyyy');
      groups.set(key, { key, label, items: [] });
    }
    groups.get(key).items.push(item);
  }
  return [...groups.values()];
}
