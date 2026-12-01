const leaseIdOf = (lease) => lease?.id ?? lease?.Id;
const valueOf = (item, key) => item?.[key] ?? item?.[key[0].toUpperCase() + key.slice(1)];
const dateOnly = (value) => String(value ?? '').slice(0, 10);
const unavailable = () => ({ state: 'unavailable', due: null, expected: 0, collected: 0 });

export function monthlyLedgerLeaseForPeriod(lease, period) {
  if (!/^\d{4}-(0[1-9]|1[0-2])$/.test(String(period ?? ''))
    || String(valueOf(lease, 'rentFrequency') ?? 'Monthly').trim().toLowerCase() !== 'monthly'
    || Number(valueOf(lease, 'rentDueDay')) !== 1) return false;
  const start = dateOnly(valueOf(lease, 'startDate'));
  const end = dateOnly(valueOf(lease, 'endDate'));
  if (!/^\d{4}-\d{2}-\d{2}$/.test(start) || !/^\d{4}-\d{2}-\d{2}$/.test(end)) return false;
  const monthStart = `${period}-01`;
  const periodEnd = new Date(`${monthStart}T00:00:00Z`);
  periodEnd.setUTCMonth(periodEnd.getUTCMonth() + 1, 0);
  return start <= monthStart && end >= periodEnd.toISOString().slice(0, 10);
}

// Charge balances are server-authoritative. A missing charge never means the period is paid.
export function propertyRentChargeState(leases, chargesByLease, period) {
  if (!/^\d{4}-(0[1-9]|1[0-2])$/.test(String(period ?? '')) || !Array.isArray(leases) || leases.length === 0) {
    return unavailable();
  }

  let due = 0;
  let expected = 0;
  let collected = 0;
  for (const lease of leases) {
    const leaseId = leaseIdOf(lease);
    const charges = chargesByLease?.get(String(leaseId)) ?? [];
    let hasCurrentCharge = false;
    for (const { type, dueDate, amount, remaining } of charges) {
      const chargePeriod = String(dueDate ?? '').slice(0, 7);
      if (type !== 'Rent' || !chargePeriod || chargePeriod > period) continue;
      if (!Number.isFinite(amount) || amount <= 0 || !Number.isFinite(remaining) || remaining < 0 || remaining > amount) {
        return unavailable();
      }
      due += remaining;
      if (chargePeriod === period) {
        hasCurrentCharge = true;
        expected += amount;
        collected += amount - remaining;
      }
    }
    if (!hasCurrentCharge) return unavailable();
  }
  return { state: due === 0 ? 'paid' : 'scheduled', due, expected, collected };
}
