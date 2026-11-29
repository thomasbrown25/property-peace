import { Box, ButtonBase, Typography } from '@mui/material';
import { Link as RouterLink } from 'react-router-dom';
import AppIcon from 'components/AppIcon';
import { useDrawer } from 'contexts/DrawerContext';
import { dashboardSidebarItemSx, dashboardSidebarRowSx } from './dashboardEntrance.mjs';

export default function OwnerQuickActions() {
  const { openMaintenanceAddDrawer } = useDrawer();
  const actions = [
    { label: 'Send message', icon: 'messages', to: '/landlord/chat?compose=new' },
    { label: 'New maintenance request', icon: 'maintenance', onClick: () => openMaintenanceAddDrawer() },
    { label: 'Create lease', icon: 'leaseAdd', to: '/landlord/leases/builder' },
    { label: 'Add property', icon: 'house', to: '/landlord/properties/add' }
  ];

  return (
    <Box component="section" aria-labelledby="owner-quick-actions-heading">
      <Typography id="owner-quick-actions-heading" component="h2" variant="h5" fontWeight={700} sx={{ mb: 1.5 }}>
        Quick actions
      </Typography>
      <Box component="ul" sx={{ m: 0, p: 0, listStyle: 'none' }}>
        {actions.map(({ label, icon, to, onClick }) => (
          <Box component="li" key={label} sx={dashboardSidebarItemSx}>
            <ButtonBase
              {...(to ? { component: RouterLink, to } : { onClick })}
              disableRipple
              sx={{
                ...dashboardSidebarRowSx,
                width: '100%',
                justifyContent: 'flex-start',
                font: 'inherit',
                textAlign: 'left'
              }}
            >
              <Box component="span" sx={{ display: 'flex', color: 'primary.main' }}>
                <AppIcon name={icon} />
              </Box>
              <Typography component="span" variant="body2" sx={{ flex: 1, minWidth: 0, fontWeight: 600, overflowWrap: 'anywhere' }}>
                {label}
              </Typography>
              <AppIcon name="arrowRight" size={14} />
            </ButtonBase>
          </Box>
        ))}
      </Box>
    </Box>
  );
}
