import { useEffect, useCallback, useRef, useState } from 'react';
import { useDispatch } from 'react-redux';
import { getPayments } from 'store/payment/payment.action';

export default function useFetchPayments(leaseId = null, refreshVersion = 0) {
  const dispatch = useDispatch();
  const requestId = useRef(0);
  const [state, setState] = useState({ leaseId: null, refreshVersion: null, payments: [], loading: true, error: null });

  const refetch = useCallback(async () => {
    if (!leaseId) return;
    const currentRequest = ++requestId.current;
    setState({ leaseId, refreshVersion, payments: [], loading: true, error: null });
    const result = await dispatch(getPayments(leaseId));
    if (currentRequest !== requestId.current) return;
    setState({ leaseId, refreshVersion, payments: result.payments, loading: false, error: result.error });
  }, [dispatch, leaseId, refreshVersion]);

  useEffect(() => {
    refetch();
    return () => { requestId.current += 1; };
  }, [refetch]);

  // Hide stale results before the effect starts the next request.
  const matchesRequest = state.leaseId === leaseId && state.refreshVersion === refreshVersion;
  return {
    payments: matchesRequest ? state.payments : [],
    loading: Boolean(leaseId) && (!matchesRequest || state.loading),
    error: matchesRequest ? state.error : null,
    refetch
  };
}
