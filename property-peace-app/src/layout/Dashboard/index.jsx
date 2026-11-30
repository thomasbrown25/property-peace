import { useEffect, useState } from 'react';
import { matchPath, Outlet, useLocation } from 'react-router-dom';
import NewMaintenancePanel from 'components/maintenance/NewMaintenancePanel';
import ExpenseAddDrawer from 'components/expense/ExpenseAddDrawer';
import LandlordMaintenanceDrawer from 'components/drawers/LandlordMaintenanceDrawer';
import RecordPaymentDrawer from 'components/drawers/RecordPaymentDrawer';
import PropertyAddWorkflowDrawer from 'components/drawers/PropertyAddWorkflowDrawer';
import ScheduleInspectionDrawer from 'components/drawers/ScheduleInspectionDrawer';

import { Container, Toolbar, Box, IconButton } from '@mui/material';
import AppIcon from 'components/AppIcon';
import { portalPageBackground } from 'themes/portalPageBackground';

// project imports
import Header, { TENANT_HEADER_HEIGHT } from './Header';
import MainDrawer from './Drawer';
import LandlordSidebar, { LANDLORD_SIDEBAR_WIDTH } from './LandlordNavigationSidebar';
import WrenLauncher from './WrenLauncher';
import Loader from 'components/Loader';

import AuthGuard from 'utils/route-guard/AuthGuard';
import SuspensionBanner from 'components/account/SuspensionBanner';
import ImpersonationBanner from 'components/admin/ImpersonationBanner';
import PageTransition from 'components/PageTransition';
import useAuth from 'hooks/useAuth';
import { useDrawer } from 'contexts/DrawerContext';
import { useDashboardLoading } from 'contexts/DashboardLoadingContext';
import { WrenConversationProvider } from 'contexts/WrenConversationContext';


import { useGetMenuMaster } from 'api/menu';

// ==============================|| MAIN LAYOUT ||============================== //

export default function DashboardLayout() {
  const { pathname, key: locationKey } = useLocation();
  const isAdminPortal = pathname === '/admin' || pathname.startsWith('/admin/');
  const isTenantPortal = pathname === '/tenant' || pathname.startsWith('/tenant/');

  const isLandlordPortal = pathname === '/landlord' || pathname.startsWith('/landlord/');
  const [adminMobileMenuOpen, setAdminMobileMenuOpen] = useState(false);
  const [adminDesktopMenuOpen, setAdminDesktopMenuOpen] = useState(true);
  const [landlordMobileMenuOpen, setLandlordMobileMenuOpen] = useState(false);
  const { menuMasterLoading, menuMaster } = useGetMenuMaster();
  const { user } = useAuth();
  const drawer = useDrawer();
  const userRoles = Array.isArray(user?.Roles) ? user?.Roles : Array.isArray(user?.roles) ? user?.roles : [];
  const hasLandlordRole = userRoles.map((r) => String(r).toLowerCase().trim()).includes('landlord');


  const [isLayoutLoading, setIsLayoutLoading] = useState(true);
  const { 
    isDashboardLoading, 
    isPropertyLoading, 
    isPropertiesLoading, 
    isLeasesLoading, 
    isLeaseLoading, 
    isMaintenancesLoading, 
    isTenantsLoading,
    isMessagesLoading,
    isReportsLoading,
    isSettingsLoading,
    isAccountingLoading
  } = useDashboardLoading();

  
  // Check if user is suspended
  const isSuspended = user?.isSuspended || user?.IsSuspended || false;

  // Hide loader once layout is ready (menu loaded)
  useEffect(() => {
    setAdminMobileMenuOpen(false);
  }, [pathname]);

  useEffect(() => {
    setLandlordMobileMenuOpen(false);
  }, [locationKey]);

  // Keep it visible longer to allow page components to start animating
  useEffect(() => {
    if (!menuMasterLoading && menuMaster) {
      // Delay to allow page components to start animating
      // Dashboard components start at 100ms delay and take 600ms to animate
      // So we need at least 700ms total, but add extra for smooth transition
      const isDashboardPage = pathname.includes('/dashboard');
      const delay = isDashboardPage ? 900 : 500; // Longer delay for dashboard page to allow components to start animating
      
      const timer = setTimeout(() => {
        setIsLayoutLoading(false);
      }, delay);
      return () => clearTimeout(timer);
    }
  }, [menuMasterLoading, menuMaster, pathname]);

  if (menuMasterLoading) return <Loader />;

  // Combined loading state: layout loading OR page-specific loading
  const isDashboardPage = pathname.includes('/dashboard');
  // Check if it's a specific property page (e.g., /landlord/property/123, not /landlord/properties)
  const isPropertyPage = pathname.match(/\/property\/\d+/) !== null;
  // Check if it's the properties list page (e.g., /landlord/properties)
  const isPropertiesPage = pathname === '/landlord/properties' || pathname.startsWith('/landlord/properties?');
  // Check if it's the canonical Finances workspace.
  const isFinancesPage = pathname === '/landlord/finances';
  // Check if it's the leases page (e.g., /landlord/leases)
  const isLeasesPage = pathname === '/landlord/leases' || pathname.startsWith('/landlord/leases?');
  // Check if it's a specific lease page (e.g., /landlord/lease/123)
  const isLeasePage = pathname.match(/\/lease\/\d+/) !== null;
  // Check if it's the maintenances page (e.g., /landlord/maintenances)
  const isMaintenancesPage = pathname === '/landlord/maintenances' || pathname.startsWith('/landlord/maintenances?');
  // Check if it's the messages page (e.g., /landlord/chat)
  const isMessagesPage = Boolean(matchPath('/landlord/chat', pathname));
  // Check if it's the reports page (e.g., /landlord/reports)
  const isReportsPage = pathname === '/landlord/reports' || pathname.startsWith('/landlord/reports?');
  const isLandlordSettingsPage = Boolean(matchPath('/landlord/settings', pathname));
  const isSettingsPage = isLandlordSettingsPage || Boolean(matchPath('/tenant/settings', pathname));
  const isFullWidthPage = isSettingsPage;
  const isWrenAiPage = Boolean(matchPath('/landlord/ai-center', pathname));
  const isChatWorkspace = isWrenAiPage || isMessagesPage;
  const showWrenLauncher = isLandlordPortal && !isWrenAiPage;
  const pageHeightSx = isChatWorkspace ? { minHeight: 0 } : {
    minHeight: 'auto !important',
    height: 'auto !important',
    '& > *': { minHeight: 'auto !important', height: 'auto !important' }
  };
  // Check if it's the accounting page (e.g., /landlord/accounting)
  const isAccountingPage = pathname === '/landlord/accounting' || pathname.startsWith('/landlord/accounting');
  const hasPageScopedMaintenanceDrawer =
    pathname.includes('/landlord/dashboard') ||
    pathname === '/landlord/maintenances' ||
    pathname.startsWith('/landlord/maintenances?') ||
    isMessagesPage ||
    pathname.match(/\/landlord\/property\/\d+/) !== null ||
    pathname === '/landlord/urgent-messages' ||
    pathname.startsWith('/landlord/urgent-messages?');
  const showGlobalMaintenanceDrawer = hasLandlordRole && !hasPageScopedMaintenanceDrawer;
  const showLoader = isLayoutLoading || 
    (isDashboardPage && isDashboardLoading) || 
    (isPropertyPage && isPropertyLoading) || 
    (isPropertiesPage && isPropertiesLoading) ||
    (isFinancesPage && isAccountingLoading) ||
    (isLeasesPage && (isLeasesLoading || isTenantsLoading)) ||
    (isLeasePage && isLeaseLoading) ||
    (isMaintenancesPage && isMaintenancesLoading) ||
    (isMessagesPage && isMessagesLoading) ||
    (isReportsPage && isReportsLoading) ||
    (isLandlordSettingsPage && isSettingsLoading) ||
    (isAccountingPage && isAccountingLoading);

  const dashboard = (
    <>
      {/* Show top loading bar when layout is loading OR dashboard components are loading */}
      {showLoader && <Loader />}
      <Box
        sx={[portalPageBackground, { display: 'flex', width: '100%', minHeight: '100dvh' }]}
      >
        {!isLandlordPortal && (
          <Header
            adminPortal={isAdminPortal}
            tenantPortal={isTenantPortal}
            adminDesktopMenuOpen={adminDesktopMenuOpen}
            onAdminMenuToggle={() => setAdminDesktopMenuOpen((open) => !open)}
            onAdminMenuOpen={() => setAdminMobileMenuOpen(true)}
          />
        )}
        {isAdminPortal && (
          <MainDrawer desktopOpen={adminDesktopMenuOpen} mobileOpen={adminMobileMenuOpen} onMobileClose={() => setAdminMobileMenuOpen(false)} />
        )}
        {isLandlordPortal && (
          <LandlordSidebar
            mobileOpen={landlordMobileMenuOpen}
            onMobileClose={() => setLandlordMobileMenuOpen(false)}
          />
        )}

        <Box 
          component="main" 
          sx={{ 
            width: isLandlordPortal ? { xs: '100%', lg: `calc(100% - ${LANDLORD_SIDEBAR_WIDTH}px)` } : '100%',
            flexGrow: 1, 
            p: isFullWidthPage || isMessagesPage ? 0 : 2.5,
            pt: isWrenAiPage ? 0 : undefined,
            pl: isWrenAiPage ? { lg: 0 } : undefined,
            pr: isWrenAiPage ? { xl: 0 } : undefined,
            pb: 0,
            display: 'flex',
            flexDirection: 'column',
            height: isChatWorkspace ? '100dvh' : 'auto',
            minHeight: isChatWorkspace ? 0 : '100dvh',
            boxSizing: 'border-box',
            minWidth: 0
          }}
        >
          {isLandlordPortal ? (
            <IconButton
              aria-label="Open landlord navigation"
              aria-expanded={landlordMobileMenuOpen}
              aria-controls={landlordMobileMenuOpen ? 'landlord-navigation' : undefined}
              onClick={() => setLandlordMobileMenuOpen(true)}
              sx={{
                display: { xs: 'inline-flex', lg: 'none' },
                alignSelf: 'flex-start',
                flexShrink: 0,
                m: 1,
                width: 40,
                height: 40,
                color: 'brand.forest',
                bgcolor: 'common.white',
                '&:hover': { bgcolor: 'common.white' }
              }}
            >
              <AppIcon name="menu" />
            </IconButton>
          ) : (
            <Toolbar sx={{ minHeight: { xs: '52px !important', sm: '60px !important' }, height: isTenantPortal ? TENANT_HEADER_HEIGHT : undefined }} />
          )}
          <Container
            maxWidth={false}
            disableGutters
            sx={{
              position: 'relative',
              flexGrow: 1,
              flexShrink: isChatWorkspace ? 1 : 0,
              flexBasis: isChatWorkspace ? 0 : 'auto',
              display: 'flex',
              flexDirection: 'column',
              ...pageHeightSx
            }}
          >
            <ImpersonationBanner />
            {isSuspended && <SuspensionBanner />}
            <Box data-testid="main-app-page-content" sx={{
              position: 'relative',
              width: '100%',
              maxWidth: 'none',
              mx: 'auto',
              px: isFullWidthPage || isMessagesPage ? 0 : { xs: 0, sm: 1, md: 1.5, lg: 2 },
              pl: isWrenAiPage ? { lg: 0 } : undefined,
              pr: isWrenAiPage ? { xl: 0 } : undefined,
              pb: showWrenLauncher && !isMessagesPage ? {
                xs: 'calc(124px + env(safe-area-inset-bottom, 0px))',
                sm: 'calc(160px + env(safe-area-inset-bottom, 0px))'
              } : undefined,
              boxSizing: 'border-box',
              minWidth: 0,
              flex: 1,
              display: 'flex',
              flexDirection: 'column',
              ...pageHeightSx
            }}>
              <PageTransition stretch={isSettingsPage || isChatWorkspace}>
                <Outlet />
              </PageTransition>
            </Box>
          </Container>
        </Box>
        {isLandlordPortal && <WrenLauncher visible={showWrenLauncher} aboveComposer={isMessagesPage} />}
        {hasLandlordRole && <NewMaintenancePanel />}
        <RecordPaymentDrawer onSuccess={drawer.notifyFinanceMutation} />
        <ExpenseAddDrawer
          open={drawer.isOpenExpenseAdd}
          onClose={drawer.closeExpenseAddDrawer}
          onSuccess={drawer.notifyFinanceMutation}
          initialSelection={drawer.expenseAddInitialSelection}
        />
        {showGlobalMaintenanceDrawer && <LandlordMaintenanceDrawer />}
        <PropertyAddWorkflowDrawer />
        <ScheduleInspectionDrawer />
      </Box>
    </>
  );

  return (
    <AuthGuard>
      {isLandlordPortal ? <WrenConversationProvider>{dashboard}</WrenConversationProvider> : dashboard}
    </AuthGuard>
  );
}
