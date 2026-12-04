import { useCallback } from 'react';
import { useSelector } from 'react-redux';
import useSWR from 'swr';
import { useDrawer } from 'contexts/DrawerContext';
import { useOrganization } from 'contexts/OrganizationContext';
import { selectProperty } from 'store/property/property.selector';
import axiosServices from 'utils/axios';
import useAuth from './useAuth';

const emptyRentRecords = [];

const fetchRentCollection = async ([url, { organizationId, propertyId, lifetime }]) => {
  const { data } = await axiosServices.get(url, {
    headers: { 'X-Organization-Id': organizationId },
    params: { lifetime, ...(propertyId ? { propertyId } : {}) }
  });
  return data.data;
};

export default function useFetchRentCollection(propertyId = null, lifetime = false, ignoreSelectedProperty = false) {
  const { user, isLoggedIn } = useAuth();
  const { currentOrganization } = useOrganization();
  const { financeMutationVersion } = useDrawer();
  const selectedProperty = useSelector(selectProperty);

  const userId = user?.id ?? user?.Id;
  const organizationId = currentOrganization?.id ?? currentOrganization?.Id;
  const roles = Array.isArray(user?.Roles) ? user.Roles : user?.roles;
  const normalizedRoles = Array.isArray(roles) ? roles.map((role) => String(role).trim().toLowerCase()) : [];
  const tenantOnly = normalizedRoles.includes('tenant') && !normalizedRoles.includes('landlord') && !normalizedRoles.includes('admin');
  const effectivePropertyId = ignoreSelectedProperty ? propertyId : selectedProperty?.id || propertyId;
  const key = isLoggedIn && userId && organizationId && !tenantOnly
    ? ['/api/rent-collection', {
        organizationId: String(organizationId),
        userId: String(userId),
        propertyId: effectivePropertyId ? String(effectivePropertyId) : null,
        lifetime,
        financeMutationVersion
      }]
    : null;

  const { data, error, isLoading, mutate } = useSWR(key, fetchRentCollection);
  const refetch = useCallback(() => mutate(), [mutate]);

  return {
    summary: data?.summary ?? null,
    rentRecords: data?.rentRecords ?? emptyRentRecords,
    loading: isLoading,
    error,
    refetch
  };
}
