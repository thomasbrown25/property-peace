import { useMemo } from 'react';
import { useSelector } from 'react-redux';
import useSWR from 'swr';
import axiosServices from 'utils/axios';
import { readChargesResponse } from 'utils/leaseCharges';
import { monthlyLedgerLeaseForPeriod, propertyRentChargeState } from 'sections/landlord/property/propertyRentChargeState.mjs';
import { getActiveOrganizationId } from 'utils/impersonationSession';

const leaseIdOf = (lease) => lease?.id ?? lease?.Id;

const fetchLeaseCharges = async ([, organizationId, leaseIds]) => new Map(await Promise.all(leaseIds.map(async (leaseId) => {
  const response = await axiosServices.get(`/api/payment/${encodeURIComponent(leaseId)}/charges`, {
    headers: { 'X-Organization-Id': String(organizationId) }
  });
  return [leaseId, readChargesResponse(response.data)];
})));

export default function usePropertyRentCharges(leases, collectionPeriod, enabled, financeMutationVersion) {
  const organizationId = useSelector((state) => getActiveOrganizationId(state.auth?.user));
  const leaseIds = useMemo(() => {
    if (!leases.every((lease) => monthlyLedgerLeaseForPeriod(lease, collectionPeriod))) return [];
    return [...new Set(leases.map(leaseIdOf).filter((id) => id != null).map(String))];
  }, [leases, collectionPeriod]);
  const key = enabled && organizationId && leaseIds.length
    ? ['property-rent-charges', organizationId, leaseIds, financeMutationVersion]
    : null;
  const { data, error, isLoading } = useSWR(key, fetchLeaseCharges, { revalidateOnFocus: false });
  const ledger = propertyRentChargeState(leases, error ? null : data, collectionPeriod);
  return { ...ledger, loading: Boolean(key) && isLoading };
}
