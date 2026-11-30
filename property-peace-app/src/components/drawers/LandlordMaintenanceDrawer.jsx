import PropTypes from 'prop-types';
import { useDrawer } from 'contexts/DrawerContext';
import MaintenanceAddDrawer from './MaintenanceAddDrawer';

export default function LandlordMaintenanceDrawer({ onAddSuccess }) {
  const drawer = useDrawer();
  if (!drawer.isOpenMaintenanceAdd) return null;

  return (
    <MaintenanceAddDrawer
      initialValues={drawer.maintenanceAddInitialValues}
      onClose={drawer.closeMaintenanceAddDrawer}
      onAddSuccess={onAddSuccess}
    />
  );
}

LandlordMaintenanceDrawer.propTypes = {
  onAddSuccess: PropTypes.func
};
