import { useCallback, useEffect, useRef, useState } from 'react';
import axiosServices from 'utils/axios';
import { applySavedPayment, buildFinancesPaymentRequestScope } from 'utils/paymentsTab';

const paymentsFrom = (response) => {
  const data = Array.isArray(response?.data)
    ? response.data
    : response?.data?.data ?? response?.data?.Data ?? response?.data;
  if (!Array.isArray(data)) throw new Error('Payment records could not be loaded.');
  return data;
};

export default function useFinancesPayments(propertyId, unitId, mutationVersion) {
  const [snapshot, setSnapshot] = useState(null);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState('');
  const [retryVersion, setRetryVersion] = useState(0);
  const requestIdRef = useRef(0);

  useEffect(() => {
    const controller = new AbortController();
    const requestId = requestIdRef.current += 1;
    const { key, params } = buildFinancesPaymentRequestScope(propertyId, unitId);
    setLoading(true);
    setError('');

    axiosServices.get('/api/payment/all', {
      params, signal: controller.signal, headers: { 'Cache-Control': 'no-cache, no-store' }
    })
      .then((response) => {
        if (requestId !== requestIdRef.current || controller.signal.aborted) return;
        setSnapshot({ key, payments: paymentsFrom(response) });
      })
      .catch((requestError) => {
        if (requestId !== requestIdRef.current || controller.signal.aborted) return;
        setError(requestError?.response?.data?.errors || requestError?.message || 'Payments could not be loaded.');
      })
      .finally(() => {
        if (requestId === requestIdRef.current && !controller.signal.aborted) setLoading(false);
      });

    return () => controller.abort();
  }, [propertyId, unitId, mutationVersion, retryVersion]);

  const retry = useCallback(() => setRetryVersion((version) => version + 1), []);
  const applyEdit = useCallback((savedPayment) => {
    requestIdRef.current += 1;
    setSnapshot((current) => current && { ...current, payments: applySavedPayment(current.payments, savedPayment) });
  }, []);
  const hasPaymentsSnapshot = snapshot?.key === buildFinancesPaymentRequestScope(propertyId, unitId).key;

  return {
    payments: hasPaymentsSnapshot ? snapshot.payments : [],
    hasPaymentsSnapshot, loading, error, available: !loading && !error, retry, applyEdit
  };
}
