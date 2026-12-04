import { useEffect, useCallback, useRef, useState } from 'react';
import { useDispatch, useSelector } from 'react-redux';
import { getAllTenants } from 'store/tenant/tenant.action';
import { selectTenants, selectTenantsLoadedAt } from 'store/tenant/tenant.selector';
import useAuth from './useAuth';

const STALE_MS = 5 * 60 * 1000; // 5 minutes

export default function useFetchTenants({ refreshOnMount = false } = {}) {
  const dispatch = useDispatch();
  const { user, isLoggedIn } = useAuth();
  const tenants = useSelector(selectTenants);
  const loadedAt = useSelector(selectTenantsLoadedAt);
  const [isLoading, setIsLoading] = useState(false);
  const requestedEntryRefresh = useRef(false);

  // force-refetch regardless of stale time (used after mutations)
  const refetch = useCallback(() => {
    if (!user?.id) return;
    setIsLoading(true);
    const request = dispatch(getAllTenants());
    request.finally(() => setIsLoading(false));
    return request;
  }, [dispatch, user?.id]);

  useEffect(() => {
    if (!isLoggedIn || !user?.id) return;
    const needsEntryRefresh = refreshOnMount && !requestedEntryRefresh.current;
    if (!needsEntryRefresh && loadedAt && Date.now() - loadedAt < STALE_MS) return;
    requestedEntryRefresh.current = true;
    refetch();
  }, [isLoggedIn, user?.id, loadedAt, refetch, refreshOnMount]);

  return { tenants, refetch, isLoading };
}
