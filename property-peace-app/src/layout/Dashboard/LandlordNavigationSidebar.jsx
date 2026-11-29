import PropTypes from 'prop-types';
import { Link, useLocation } from 'react-router-dom';
import {
  BellOutlined,
  CalendarOutlined,
  CreditCardOutlined,
  DashboardOutlined,
  FileTextOutlined,
  HomeOutlined,
  MessageOutlined,
  ProfileOutlined,
  QuestionCircleOutlined,
  RobotOutlined,
  SettingOutlined,
  ShopOutlined,
  ToolOutlined,
  UserOutlined
} from '@ant-design/icons';
import {
  alpha,
  Badge,
  Box,
  Divider,
  Drawer,
  List,
  ListItemButton,
  ListItemIcon,
  ListItemText,
  useMediaQuery
} from '@mui/material';
import landlordLogo from 'assets/images/logos/property-peace-dark-2.png';
import { brand, portalSurfaces } from 'themes/brand';
import useFetchNotifications from 'hooks/useFetchNotifications';
import { useSubscriptionStatus } from 'hooks/useSubscription';
import Profile from './Header/HeaderContent/Profile';

export const LANDLORD_SIDEBAR_WIDTH = 236;

const mobileSidebarWidth = 276;
const sidebarSurface = { bgcolor: 'common.white', color: brand.forest, backgroundImage: 'none' };
const sidebarDivider = alpha(brand.forest, 0.18);

const mainItems = [
  { label: 'Dashboard', to: '/landlord/dashboard', icon: DashboardOutlined, match: /^\/landlord(?:\/dashboard)?\/?$/ },
  { label: 'Messages', to: '/landlord/chat', icon: MessageOutlined, match: /^\/landlord\/chat(?:\/|$)/ },
  { label: 'Properties', to: '/landlord/properties', icon: HomeOutlined, match: /^\/landlord\/(?:properties|property|unit)(?:\/|$)/ },
  { label: 'Payments', to: '/landlord/finances?tab=payments', icon: CreditCardOutlined, match: /^\/landlord\/(?:finances|accounting|expenses|payments)(?:\/|$)/ },
  { label: 'Maintenance', to: '/landlord/maintenances', icon: ToolOutlined, match: /^\/landlord\/(?:maintenances|maintenance)(?:\/|$)/ },
  { label: 'Wren AI', to: '/landlord/ai-center', icon: RobotOutlined, match: /^\/landlord\/ai-center(?:\/|$)/ },
  { label: 'Tenants', to: '/landlord/tenants', icon: UserOutlined, match: /^\/landlord\/(?:tenants|renter-profile)(?:\/|$)/ },
  { label: 'Leases', to: '/landlord/leases', icon: ProfileOutlined, match: /^\/landlord\/(?:leases|lease)(?:\/|$)/ },
  { label: 'Documents', to: '/landlord/documents', icon: FileTextOutlined, match: /^\/landlord\/(?:documents|files)(?:\/|$)/ },
  { label: 'Calendar', to: '/landlord/calendar', icon: CalendarOutlined, match: /^\/landlord\/calendar(?:\/|$)/ },
  { label: 'Listings', to: '/landlord/listings', icon: ShopOutlined, match: /^\/landlord\/(?:listings|listing)(?:\/|$)/ }
];

const utilityItems = [
  { label: 'Settings', to: '/landlord/settings', icon: SettingOutlined, match: /^\/landlord\/settings(?:\/|$)/ },
  { label: 'Notifications', to: '/landlord/notifications', icon: BellOutlined, match: /^\/landlord\/notifications(?:\/|$)/, alwaysEnabled: true, showUnreadCount: true },
  { label: 'Help', to: '/landlord/help', icon: QuestionCircleOutlined, match: /^\/landlord\/help(?:\/|$)/, alwaysEnabled: true }
];

export default function LandlordSidebar({ mobileOpen, onMobileClose }) {
  const { pathname } = useLocation();
  const desktop = useMediaQuery((theme) => theme.breakpoints.up('lg'));
  const onNavigate = desktop ? undefined : onMobileClose;
  const { unreadCount } = useFetchNotifications();
  const { status: subscriptionStatus } = useSubscriptionStatus();
  const trialExpired =
    subscriptionStatus?.isTrialActive &&
    (subscriptionStatus.trialDaysRemaining == null || subscriptionStatus.trialDaysRemaining <= 0);
  const actionPopperProps = {
    placement: desktop ? 'right-end' : 'top',
    disablePortal: !desktop,
    popperOptions: {
      modifiers: [
        { name: 'offset', options: { offset: [0, 8] } },
        { name: 'preventOverflow', options: { padding: 8, tether: false } }
      ]
    },
    sx: (theme) => ({
      zIndex: theme.zIndex.modal,
      ...(!desktop && {
        '& .MuiPaper-root': {
          minWidth: 0,
          maxWidth: `min(${mobileSidebarWidth - 16}px, calc(90vw - 16px))`,
          maxHeight: 'calc(100dvh - 80px)',
          overflowY: 'auto'
        }
      })
    })
  };

  const renderItem = (item) => {
    const Icon = item.icon;
    const active = item.match.test(pathname);
    const unread = item.showUnreadCount ? unreadCount : 0;
    return (
      <ListItemButton
        key={item.label}
        component={Link}
        to={item.to}
        disabled={trialExpired && !item.alwaysEnabled}
        selected={active}
        aria-label={unread > 0 ? `${item.label}, ${unread} unread` : undefined}
        aria-current={active ? 'page' : undefined}
        onClick={onNavigate}
        sx={{
          minHeight: 32,
          mx: 1.25,
          my: 0.25,
          px: 1.25,
          py: 0,
          borderRadius: 1.75,
          color: 'inherit',
          '&:hover, &.Mui-selected, &.Mui-selected:hover': { bgcolor: portalSurfaces.light.nested },
          '&.Mui-selected, &.Mui-selected .MuiListItemIcon-root': { color: 'inherit' },
          '&.Mui-disabled': { color: 'inherit', opacity: 0.42 }
        }}
      >
        <ListItemIcon sx={{ minWidth: 36, color: 'inherit', justifyContent: 'center' }}>
          <Badge badgeContent={unread} color="primary" max={99} aria-hidden="true">
            <Icon style={{ fontSize: 18 }} />
          </Badge>
        </ListItemIcon>
        <ListItemText primary={item.label} sx={{ my: 0 }} primaryTypographyProps={{ fontSize: 14, fontWeight: active ? 600 : 400 }} />
      </ListItemButton>
    );
  };

  return (
    <Drawer
      variant={desktop ? 'permanent' : 'temporary'}
      open={desktop || mobileOpen}
      onClose={onMobileClose}
      PaperProps={{ id: 'landlord-navigation' }}
      sx={{
        width: { lg: LANDLORD_SIDEBAR_WIDTH },
        flexShrink: 0,
        '& .MuiDrawer-paper': {
          width: { xs: mobileSidebarWidth, lg: LANDLORD_SIDEBAR_WIDTH },
          maxWidth: '90vw',
          height: '100dvh',
          boxSizing: 'border-box',
          ...sidebarSurface,
          borderRight: { lg: `1px solid ${sidebarDivider}` }
        }
      }}
    >
      <Box component="nav" aria-label="Landlord navigation" sx={{ display: 'flex', flexDirection: 'column', flex: 1, minHeight: 0 }}>
        <Box
          component={Link}
          to="/landlord/dashboard"
          aria-label="Property Peace home"
          onClick={onNavigate}
          sx={{ alignSelf: 'flex-start', flexShrink: 0, mx: 2.5, mt: 2.5, mb: 1.75, lineHeight: 0, borderRadius: 0.5 }}
        >
          <Box component="img" src={landlordLogo} alt="Property Peace" sx={{ display: 'block', width: 120, height: 'auto' }} />
        </Box>
        <List disablePadding sx={{ overflowY: 'auto', minHeight: 0 }}>
          {mainItems.map(renderItem)}
        </List>

        <List disablePadding sx={{ mt: 'auto', pb: 0.5 }}>
          <Divider sx={{ my: 1.25, mx: 2, borderColor: sidebarDivider }} />
          {utilityItems.map(renderItem)}
        </List>
      </Box>
      <Box
        role="group"
        aria-label="Landlord shortcuts"
        sx={{
          display: 'flex',
          alignItems: 'center',
          gap: 0.75,
          px: 1.5,
          py: 1,
          flexShrink: 0,
          borderTop: `1px solid ${sidebarDivider}`,
          '& > .MuiBox-root': { ml: 0 },
          '& > .MuiBox-root > .MuiButtonBase-root': {
            color: 'inherit',
            '&:hover': { bgcolor: portalSurfaces.light.nested }
          }
        }}
      >
        <Profile sidebar popperProps={actionPopperProps} />
      </Box>
    </Drawer>
  );
}

LandlordSidebar.propTypes = {
  mobileOpen: PropTypes.bool,
  onMobileClose: PropTypes.func
};
