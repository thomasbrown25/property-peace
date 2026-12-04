import { useCallback, useEffect, useRef, useState } from 'react';
import { useDispatch, useSelector } from 'react-redux';
import { getPropertyById, setProperty } from 'store/property/property.action';
import { selectProperty, selectProperties } from 'store/property/property.selector';

export default function useFetchProperty(propertyId, organizationId = null, enabled = true) {
  const dispatch = useDispatch();
  const selectedProperty = useSelector(selectProperty);
  const allProperties = useSelector(selectProperties);
  const [failedScopeKey, setFailedScopeKey] = useState(null);
  const [detailResult, setDetailResult] = useState(null);
  const scopeKey = propertyId ? `${organizationId ?? 'unscoped'}:${propertyId}` : null;
  const currentScopeKey = useRef(scopeKey);
  const latestRequestId = useRef(0);
  currentScopeKey.current = scopeKey;

  // Legacy consumers can render the property list projection while the detail loads.
  useEffect(() => {
    if (!enabled || !propertyId || organizationId) return;
    const id = Number(propertyId);
    if (selectedProperty?.id === id) return; // already correct, nothing to do

    const cached = allProperties?.find((p) => p.id === id);
    if (cached) {
      dispatch(setProperty(cached));
    }
  }, [enabled, organizationId, propertyId]); // intentionally omit allProperties/selectedProperty to run once on mount

  const refetch = useCallback(async () => {
    if (!enabled || !propertyId) return;
    const requestId = ++latestRequestId.current;
    setFailedScopeKey(null);
    const result = await dispatch(getPropertyById(propertyId, organizationId));
    if (currentScopeKey.current !== scopeKey || requestId !== latestRequestId.current) return result;

    const property = result?.data;
    const loadedOrganizationId = property?.organizationId ?? property?.OrganizationId;
    const matchesOrganization = organizationId == null || loadedOrganizationId == null || String(loadedOrganizationId) === String(organizationId);
    if (result?.success && String(property?.id ?? property?.Id) === String(propertyId) && matchesOrganization) {
      setDetailResult({ property, scopeKey });
    } else {
      setFailedScopeKey(scopeKey);
    }
    return result;
  }, [dispatch, enabled, organizationId, propertyId, scopeKey]);

  useEffect(() => {
    setFailedScopeKey(null);
    setDetailResult(null);
  }, [scopeKey]);

  useEffect(() => {
    refetch();
  }, [refetch]);

  const detail = detailResult?.scopeKey === scopeKey ? detailResult.property : null;
  return { refetch, selectedProperty: organizationId ? detail : selectedProperty, error: Boolean(scopeKey && failedScopeKey === scopeKey), detailReady: Boolean(detail) };
}
