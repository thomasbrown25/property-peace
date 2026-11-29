import { isDetachedSingleUnitType } from '../../../utils/propertyType.js';
import { getLeasePaymentOrigin } from '../../../utils/leasePaymentActivity.js';

export const hasFinanceUnits = property =>
  (property?.units?.length ?? property?.Units?.length ?? 0) > 1 ||
  !isDetachedSingleUnitType(property?.propertyType ?? property?.PropertyType);

export function financeUnitName(record, property) {
  const unitId = record.unitId ?? record.UnitId ?? record.lease?.unitId;
  const unit = (property?.units ?? property?.Units ?? []).find(item => String(item.id ?? item.Id) === String(unitId));
  return record.unitName || record.UnitName || record.lease?.unitName || unit?.name || unit?.Name || (unitId != null ? `Unit #${unitId}` : 'Property-wide');
}

export const paymentCategory = record => record.depositId != null || String(record.type).toLowerCase() === 'deposit'
  ? 'Deposit' : record.feeId != null ? record.feeName || 'Fee' : 'Rent payment';

function paymentLease(record, property) {
  const leaseId = record.leaseId ?? record.LeaseId ?? record.lease?.id;
  if (leaseId == null) return undefined;
  const units = property?.units ?? property?.Units ?? [];
  const leases = [property?.lease ?? property?.Lease, ...(property?.leases ?? property?.Leases ?? []),
    ...units.flatMap(unit => [unit.lease ?? unit.Lease, ...(unit.leases ?? unit.Leases ?? [])])];
  return leases.find(item => item && String(item.id ?? item.Id) === String(leaseId));
}

function tenantFullName(tenant) {
  return [tenant?.firstname ?? tenant?.firstName ?? tenant?.Firstname,
    tenant?.lastname ?? tenant?.lastName ?? tenant?.Lastname].filter(Boolean).join(' ').trim();
}

export function paymentTenantName(record, property) {
  const name = record.tenantName || record.lease?.tenantName;
  if (name?.trim()) return name.trim();
  const lease = paymentLease(record, property);
  return tenantFullName((lease?.tenants ?? lease?.Tenants ?? [])[0]) || '—';
}

export function paymentActivityTitle(record, property) {
  const payerId = record.tenantId ?? record.TenantId;
  const recordedName = (record.tenantName ?? record.TenantName)?.trim();
  // The API can supply a lease tenant's name even when no payer was selected.
  if (payerId != null && recordedName) return `Money received from ${recordedName}`;

  const payerKey = payerId ?? record.createdByUserId ?? record.CreatedByUserId;
  const lease = paymentLease(record, property);
  const tenants = lease?.tenants ?? lease?.Tenants ?? [];
  const payer = payerKey == null ? undefined : tenants.find(tenant => {
    const key = payerId != null ? tenant.id ?? tenant.Id : tenant.userId ?? tenant.UserId;
    return String(key) === String(payerKey);
  });
  // Lease DTOs may omit tenants who moved units. The payment includes the full roster count.
  const leaseTenantCount = record.leaseTenantCount ?? record.LeaseTenantCount;
  const onlyTenantName = payerId == null && leaseTenantCount === 1 && getLeasePaymentOrigin(record) === 'manual entry'
    ? recordedName
    : undefined;
  const name = tenantFullName(payer) || onlyTenantName;
  return name ? `Money received from ${name}` : 'Money received';
}

export function combinePropertyFinances(payments = [], expenses = [], propertyId) {
  const matchesProperty = record => {
    const id = record.propertyId ?? record.PropertyId ?? record.property?.id ?? record.lease?.propertyId;
    return id == null || String(id) === String(propertyId);
  };
  return [
    ...payments.filter(matchesProperty).map(record => ({ kind: 'income', record, date: record.paymentDate || record.date })),
    ...expenses.filter(matchesProperty).map(record => ({ kind: 'expense', record, date: record.expenseDate }))
  ].sort((a, b) => new Date(b.date || 0) - new Date(a.date || 0));
}
