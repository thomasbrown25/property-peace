import { rentalMode } from './rentalMode.js';
import { getPropertyOccupancy, getUnitActiveLease, isActiveOccupancyLease } from './occupancy.mjs';
import { getLeaseHeaderBalance } from './leaseHeaderSummary.js';
import { isHighPriorityMaintenanceRequest } from './maintenanceStatus.js';
import { normalizeRentCollectionMetrics } from './rentCollectionMetrics.js';
import { isDetachedSingleUnitType } from './propertyType.js';

const formatDollars = new Intl.NumberFormat('en-US', { style: 'currency', currency: 'USD' });
const LEASE_EXPIRATION_WINDOW_DAYS = 90;

export function getPropertyOverdueRent(propertyId, records = [], unavailable = false) {
  if (unavailable || !Array.isArray(records)) return null;
  return records.filter((record) => String(read(record, 'propertyId', 'PropertyId')) === String(propertyId))
    .reduce((total, record) => total + getLeaseHeaderBalance(record).overdueAmount, 0);
}

const read = (item, camel, pascal) => item?.[camel] ?? item?.[pascal];

export function getOwnerRentOverview(summary) {
  if (read(summary, 'propertyId', 'PropertyId') != null ||
      read(summary, 'expectedThisMonth', 'ExpectedThisMonth') == null ||
      read(summary, 'collectedThisMonth', 'CollectedThisMonth') == null) return null;

  const period = read(summary, 'period', 'Period');
  const overdue = Number(read(summary, 'overdue', 'Overdue'));
  return {
    ...normalizeRentCollectionMetrics(summary),
    period: /^\d{4}-(0[1-9]|1[0-2])$/.test(period) ? period : null,
    overdue: Number.isFinite(overdue) && overdue > 0 ? overdue : 0
  };
}

export function getOwnerProperties(properties = [], now = new Date()) {
  return (properties || []).filter((property) => read(property, 'id', 'Id') != null).map((property) => {
    const id = read(property, 'id', 'Id');
    const shortStayUnit = (read(property, 'units', 'Units') || []).find(
      (unit) => rentalMode(unit) === 'shortTerm' && read(unit, 'id', 'Id') != null
    );
    return {
      id,
      name: read(property, 'name', 'Name') || read(property, 'streetAddress', 'StreetAddress') || 'Property',
      address: [read(property, 'streetAddress', 'StreetAddress'), read(property, 'city', 'City'), read(property, 'state', 'State')].filter(Boolean).join(', '),
      imageUrl: read(property, 'mainImageUrl', 'MainImageUrl') || read(property, 'images', 'Images')?.[0]?.blobUrl || null,
      original: property,
      isSingleUnit: isDetachedSingleUnitType(read(property, 'propertyType', 'PropertyType')),
      activeLeaseCount: getPropertyOccupancy(property, now).occupiedUnits,
      href: `/landlord/property/${encodeURIComponent(id)}`,
      shortStayHref: shortStayUnit
        ? `/landlord/property/${encodeURIComponent(id)}/unit/${encodeURIComponent(read(shortStayUnit, 'id', 'Id'))}/short-stay`
        : null
    };
  }).sort((a, b) => Number(b.activeLeaseCount > 0) - Number(a.activeLeaseCount > 0) || a.name.localeCompare(b.name, 'en', { sensitivity: 'base' }));
}

export function getPropertyRentDueDate(propertyId, records = [], unavailable = false) {
  if (unavailable || !Array.isArray(records)) return null;
  const dates = records
    .filter((record) => String(read(record, 'propertyId', 'PropertyId')) === String(propertyId))
    .map((record) => {
      const value = read(record, 'dueDate', 'DueDate');
      const date = typeof value === 'string' ? value.slice(0, 10) : null;
      return /^\d{4}-\d{2}-\d{2}$/.test(date || '') && !Number.isNaN(Date.parse(`${date}T12:00:00Z`)) ? date : null;
    })
    .filter(Boolean)
    .sort();
  return dates[0] ?? null;
}

export function getPropertyMonthRent(propertyId, records = [], unavailable = false) {
  if (unavailable || !Array.isArray(records)) return null;
  const matching = records.filter((record) => String(read(record, 'propertyId', 'PropertyId')) === String(propertyId));
  if (matching.some((record) => read(record, 'currentMonthExpected', 'CurrentMonthExpected') == null || read(record, 'currentMonthCollected', 'CurrentMonthCollected') == null)) return null;
  const amount = (value) => Number.isFinite(Number(value)) ? Math.max(0, Number(value)) : 0;
  const expected = matching.reduce((total, record) => total + amount(read(record, 'currentMonthExpected', 'CurrentMonthExpected')), 0);
  const paid = matching.reduce((total, record) => total + amount(read(record, 'currentMonthCollected', 'CurrentMonthCollected')), 0);
  return { expected, paid, percent: expected > 0 ? Math.min(100, (paid * 100) / expected) : 0 };
}

export function getOwnerNextStep({ reminders = [] } = {}) {
  const reminder = reminders[0];
  if (reminder) {
    return {
      title: reminder.title,
      label: 'Scheduled for today',
      href: reminder.type === 'rent' && reminder.leaseId != null && reminder.leaseId !== ''
        ? `/landlord/leases/${encodeURIComponent(reminder.leaseId)}`
        : reminder.type === 'maintenance' ? '/landlord/maintenances' : '/landlord/dashboard?tab=tasks'
    };
  }
  return null;
}

export function getOwnerAttentionItems({ properties = [], rentSummary, maintenanceRequests = [], reminders = [] } = {}, now = new Date()) {
  const items = [];
  const urgentRequests = maintenanceRequests.filter(isHighPriorityMaintenanceRequest);
  if (urgentRequests.length) {
    const [request] = urgentRequests;
    const single = urgentRequests.length === 1;
    const requestId = read(request, 'id', 'Id');
    items.push({
      key: 'urgent-maintenance',
      label: single ? '1 urgent maintenance request' : `${urgentRequests.length} urgent maintenance requests`,
      detail: single ? read(request, 'title', 'Title') : undefined,
      href: single && requestId != null ? `/landlord/maintenance/${encodeURIComponent(requestId)}` : '/landlord/maintenances'
    });
  }

  const overdue = getOwnerRentOverview(rentSummary)?.overdue;
  if (overdue > 0) {
    items.push({
      key: 'overdue-rent',
      label: `${formatDollars.format(overdue)} in overdue rent`,
      href: '/landlord/leases?view=overdue'
    });
  }

  const next = getOwnerNextStep({ reminders });
  if (next) {
    items.push({ key: 'scheduled-today', label: next.title, detail: next.label, href: next.href });
  }

  const firstDayOutsideWindow = new Date(now);
  firstDayOutsideWindow.setUTCDate(now.getUTCDate() + LEASE_EXPIRATION_WINDOW_DAYS + 1);
  const today = now.toISOString().slice(0, 10);
  const expiringLeases = [];
  const unleasedProperties = [];

  for (const property of getOwnerProperties(properties, now)) {
    const { original } = property;
    if (read(original, 'isActive', 'IsActive') === false || read(original, 'isDeleted', 'IsDeleted')) continue;
    const longTermUnits = (read(original, 'units', 'Units') || []).filter((unit) =>
      read(unit, 'id', 'Id') != null &&
      !read(unit, 'isDeleted', 'IsDeleted') &&
      String(read(unit, 'status', 'Status') || '').toLowerCase() !== 'draft' &&
      String(rentalMode(unit)).toLowerCase() === 'longterm'
    );
    const activeLeases = longTermUnits.map((unit) => getUnitActiveLease(unit, now)).filter(Boolean);
    for (const lease of activeLeases) {
      if (!isActiveOccupancyLease(lease, firstDayOutsideWindow)) expiringLeases.push({ lease, property });
    }

    if (longTermUnits.length && !activeLeases.length) {
      const hasScheduledLease = longTermUnits.some((unit) => {
        const leases = read(unit, 'leases', 'Leases') || [];
        return [...leases, read(unit, 'lease', 'Lease')].some((lease) => {
          const start = read(lease, 'startDate', 'StartDate');
          return typeof start === 'string' && start.slice(0, 10) > today && isActiveOccupancyLease(lease, start);
        });
      });
      if (!hasScheduledLease) unleasedProperties.push(property);
    }
  }

  if (expiringLeases.length) {
    const [{ lease, property }] = expiringLeases;
    const single = expiringLeases.length === 1;
    const leaseId = read(lease, 'id', 'Id');
    items.push({
      key: 'expiring-leases',
      label: single ? '1 lease expiring soon' : `${expiringLeases.length} leases expiring soon`,
      detail: single ? property.name : undefined,
      href: single && leaseId != null ? `/landlord/leases/${encodeURIComponent(leaseId)}` : '/landlord/leases?view=renewals'
    });
  }
  if (unleasedProperties.length) {
    const [property] = unleasedProperties;
    const single = unleasedProperties.length === 1;
    items.push({
      key: 'unleased-properties',
      label: single ? '1 property without an active lease' : `${unleasedProperties.length} properties without active leases`,
      detail: single ? property.name : undefined,
      href: single ? property.href : '/landlord/properties'
    });
  }
  return items;
}
