import { useEffect, useRef } from 'react';
import { useDrawer } from 'contexts/DrawerContext';
import useFetchAllPayments from 'hooks/useFetchAllPayments';
import PropertyStory from './PropertyStory';

export default function PropertyOverview({ property, propertyId }) {
  const { financeMutationVersion } = useDrawer();
  const { refetch } = useFetchAllPayments();
  const lastFinanceMutationVersion = useRef(financeMutationVersion);

  useEffect(() => {
    if (lastFinanceMutationVersion.current === financeMutationVersion) return;
    lastFinanceMutationVersion.current = financeMutationVersion;
    refetch();
  }, [financeMutationVersion, refetch]);

  return <PropertyStory property={property} propertyId={propertyId} compact />;
}
