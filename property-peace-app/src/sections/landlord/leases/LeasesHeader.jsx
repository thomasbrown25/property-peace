import ManagementPageHeader from 'components/headers/ManagementPageHeader';

export default function LeasesHeader({ actions }) {
  return (
    <ManagementPageHeader
      title="Leases"
      showBreadcrumbs={false}
      actions={actions}
    />
  );
}
