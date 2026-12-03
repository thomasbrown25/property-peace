import { useEffect, useState } from 'react';
import { useSelector } from 'react-redux';
import { alpha, Box, Button, CircularProgress, LinearProgress, Stack, Typography, useTheme } from '@mui/material';
import useAuth from 'hooks/useAuth';
import { useOrganization } from 'contexts/OrganizationContext';
import { selectPropertiesLoadStatus } from 'store/property/property.selector';
import { getRecentPropertyStorageKey, PROPERTY_VISITED_EVENT, readPropertyVisitDates, sortPropertiesByLastVisit } from 'utils/recentlyViewedProperties';
import { Link as RouterLink } from 'react-router-dom';
import { format } from 'date-fns';
import AppIcon from 'components/AppIcon';
import BrandedIcon from 'components/BrandedIcon';
import { getTableStyles } from 'themes/tableStyles';
import OwnerHomeSidebar from './OwnerHomeSidebar';
import OwnerNeedsAttention from './OwnerNeedsAttention';
import OwnerQuickActions from './OwnerQuickActions';
import OwnerRentOverview from './OwnerRentOverview';
import OwnerSetupTodos from './OwnerSetupTodos';
import { dashboardEntranceDelay, dashboardRaisedRowSx, dashboardRowLiftSx, dashboardRowLinkSx, dashboardSlideDownSx } from './dashboardEntrance.mjs';
import { getOwnerAttentionItems, getOwnerProperties, getPropertyMonthRent, getPropertyRentDueDate } from 'utils/ownerHome';
import { getPropertyRentBalance } from 'utils/leaseHeaderSummary';

const money = (value) => new Intl.NumberFormat('en-US', { style: 'currency', currency: 'USD', maximumFractionDigits: 2 }).format(value);
const graceMoney = new Intl.NumberFormat('en-US', { style: 'currency', currency: 'USD', trailingZeroDisplay: 'stripIfInteger' });
const columns = 'minmax(190px, 1.3fr) minmax(220px, 1.75fr) minmax(110px, .8fr) minmax(150px, 1fr)';
const propertyRowLimit = 8;

export default function OwnerTodayHome({
  reminders = [],
  properties = [],
  propertiesLoading = false,
  propertiesError = false,
  rentSummary,
  rentRecords = [],
  rentLoading = false,
  rentError = false,
  rentReady = false,
  maintenanceRequests,
  attentionLoading = false,
  attentionError = false,
  paymentAccountStatus
}) {
  const theme = useTheme();
  const { user } = useAuth();
  const { currentOrganization } = useOrganization();
  const organizationId = currentOrganization?.id ?? currentOrganization?.Id;
  const propertiesStatus = useSelector((state) => selectPropertiesLoadStatus(state, organizationId));
  const firstName = [user?.firstName, user?.firstname, user?.FirstName, user?.Firstname]
    .find((name) => typeof name === 'string' && name.trim())?.trim();
  const visitScope = getRecentPropertyStorageKey(user);
  const [visitState, setVisitState] = useState(() => ({ scope: visitScope, dates: readPropertyVisitDates(user) }));
  const visitDates = visitState.scope === visitScope ? visitState.dates : readPropertyVisitDates(user);

  useEffect(() => {
    const refreshVisits = () => setVisitState({ scope: visitScope, dates: readPropertyVisitDates(user) });
    refreshVisits();
    window.addEventListener(PROPERTY_VISITED_EVENT, refreshVisits);
    window.addEventListener('storage', refreshVisits);
    return () => {
      window.removeEventListener(PROPERTY_VISITED_EVENT, refreshVisits);
      window.removeEventListener('storage', refreshVisits);
    };
  }, [user, visitScope]);

  const tableStyles = getTableStyles(theme);
  const attentionItems = getOwnerAttentionItems({
    properties: propertiesStatus === 'ready' ? properties : undefined,
    rentSummary: rentReady && !rentError ? rentSummary : undefined,
    maintenanceRequests,
    reminders
  });
  const places = sortPropertiesByLastVisit(getOwnerProperties(properties), visitDates);

  return (
    <Box sx={{ width: '100%', minWidth: 0, pb: 2 }}>
      <Box sx={{ pt: { xs: 1, md: 1.5 } }}>
        <Typography variant="overline" sx={{ color: 'text.secondary', letterSpacing: '0.12em', fontWeight: 700 }}>
          {format(new Date(), 'EEEE, MMMM d')}
        </Typography>
        <Typography component="h1" sx={{ mt: 0.5, fontFamily: 'Poppins, Public Sans, sans-serif', fontSize: { xs: '1.5rem', md: '1.8rem' }, fontWeight: 700, lineHeight: 1.2, color: 'text.primary', overflowWrap: 'anywhere' }}>
          {firstName ? `Welcome back, ${firstName}!` : 'Welcome back!'}
        </Typography>
      </Box>
      <Box sx={{
        display: 'grid',
        gridTemplateAreas: { xs: '"setup" "main" "sidebar"', lg: '"main setup" "main sidebar"' },
        gridTemplateColumns: { xs: 'minmax(0, 1fr)', lg: 'minmax(0, 1fr) 320px' },
        gridTemplateRows: { lg: 'auto 1fr' },
        columnGap: { lg: 4 },
        alignItems: 'start'
      }}>
        <Box sx={{ gridArea: 'setup', minWidth: 0 }}>
          <OwnerSetupTodos paymentAccountStatus={paymentAccountStatus} propertyCount={properties?.length} propertiesStatus={propertiesStatus} />
        </Box>
        <Box sx={{ gridArea: 'main', minWidth: 0 }}>
      <OwnerRentOverview
        summary={rentSummary}
        loading={rentLoading || !rentReady}
        error={rentError}
        emptyPortfolio={propertiesStatus === 'ready' && properties?.length === 0}
      />
      <Box component="section" aria-labelledby="owner-properties-heading" sx={{ py: { xs: 3, md: 4 }, borderBottom: '1px solid', borderColor: 'divider' }}>
        <Stack direction="row" alignItems="center" justifyContent="space-between" gap={2} sx={{ mb: 1.5 }}>
          <Typography id="owner-properties-heading" component="h2" variant="h5" sx={{ fontWeight: 700 }}>Your properties</Typography>
          <Button component={RouterLink} to="/landlord/properties" size="small" sx={{ textTransform: 'none' }}>View all</Button>
        </Stack>
        {propertiesLoading && !places.length ? <CircularProgress aria-label="Loading properties" size={24} /> : propertiesError && !places.length ? (
          <Typography color="text.secondary">Properties could not be loaded. Try again later.</Typography>
        ) : places.length ? (
          <Box style={{ ...tableStyles.container, backgroundColor: 'transparent' }}>
            <Box>
              <Box style={{ ...tableStyles.header, borderBottom: tableStyles.headerCell.borderBottom }} sx={{ display: { xs: 'none', xl: 'grid' }, gridTemplateColumns: columns, gap: 2, px: 2, py: 1.15, borderRadius: '7px 7px 0 0' }}>
                {['Property', 'Rent paid', 'Rent status', 'Next rent due'].map((label) => (
                  <Typography key={label} style={{ ...tableStyles.headerCell, padding: 0, borderBottom: 0 }}>{label}</Typography>
                ))}
              </Box>
              {places.slice(0, propertyRowLimit).map((property, index) => {
                const propertyIcon = property.isSingleUnit ? 'house' : 'properties';
                const rentUnavailable = rentError || !rentReady;
                const rent = getPropertyMonthRent(property.id, rentRecords, rentUnavailable);
                const rentBalance = getPropertyRentBalance(property.id, rentRecords, rentUnavailable);
                const { overdue = 0, inGrace = 0 } = rentBalance ?? {};
                const dueDate = getPropertyRentDueDate(property.id, rentRecords, rentUnavailable);
                return (
                  <Box
                    component={RouterLink}
                    to={property.href}
                    key={property.id}
                    style={{ '--dashboard-deal-delay': dashboardEntranceDelay(index) }}
                    sx={{
                      ...dashboardSlideDownSx,
                      ...dashboardRaisedRowSx,
                      ...dashboardRowLiftSx,
                      ...dashboardRowLinkSx,
                      bgcolor: 'background.paper',
                      display: 'grid',
                      gridTemplateColumns: { xs: 'minmax(0, 1fr)', xl: columns },
                      alignItems: 'center',
                      gap: { xs: 1.5, xl: 2 },
                      px: 2,
                      py: 1.5,
                      borderTop: index ? '1px solid' : 0,
                      borderColor: 'divider',
                      ...(index === 0 && {
                        borderTopLeftRadius: { xs: '7px', xl: 0 },
                        borderTopRightRadius: { xs: '7px', xl: 0 }
                      }),
                      ...(index === places.length - 1 && {
                        borderBottomLeftRadius: '7px',
                        borderBottomRightRadius: '7px'
                      })
                    }}
                  >
                    <Stack direction="row" spacing={1.4} alignItems="center" sx={{ minWidth: 0 }}>
                      <Box aria-hidden="true" sx={{ display: 'grid', placeItems: 'center', width: 30, height: 30, flexShrink: 0, color: 'primary.main' }}>
                        <BrandedIcon name={propertyIcon} size={28} fallback={<AppIcon name={propertyIcon} size={18} />} />
                      </Box>
                      <Typography sx={{ minWidth: 0, fontWeight: 700, color: 'text.primary', overflowWrap: 'anywhere', lineHeight: 1.3 }}>{property.name}</Typography>
                    </Stack>
                    <Box>
                      <Typography sx={{ display: { xs: 'block', xl: 'none' }, mb: 0.5, fontSize: '0.66rem', fontWeight: 750, textTransform: 'uppercase', color: 'text.secondary' }}>Rent paid</Typography>
                      {property.activeLeaseCount === 0 ? <Typography sx={{ fontSize: '0.8rem', color: 'text.secondary' }}>No lease</Typography> : rentLoading && !rentReady ? <Typography sx={{ fontSize: '0.75rem', color: 'text.secondary' }}>Loading rent…</Typography> : rent ? (
                        <>
                          <Stack
                            direction="row"
                            justifyContent="space-between"
                            alignItems="baseline"
                            spacing={1}
                            sx={{ whiteSpace: 'nowrap', overflowX: 'auto' }}
                          >
                            <Typography sx={{ fontSize: '0.8rem', fontWeight: 650 }}>{money(rent.paid)} of {money(rent.expected)}</Typography>
                            <Typography sx={{ fontSize: '0.72rem', color: 'text.secondary' }}>{Math.round(rent.percent)}%</Typography>
                          </Stack>
                          <LinearProgress variant="determinate" value={rent.percent} aria-label={`${property.name} rent paid this month`} sx={{ mt: 0.65, height: 5, borderRadius: 8, bgcolor: rent.paid === 0 ? theme.palette.grey[theme.palette.mode === 'dark' ? 700 : 300] : alpha(theme.palette.divider, 0.3), '& .MuiLinearProgress-bar': { borderRadius: 8, bgcolor: theme.palette.success.main } }} />
                          {rent.expected === 0 && <Typography sx={{ mt: 0.55, fontSize: '0.7rem', color: 'text.secondary' }}>No rent scheduled this month</Typography>}
                        </>
                      ) : <Typography sx={{ fontSize: '0.75rem', color: 'text.secondary' }}>{rentError ? 'Rent data unavailable' : rentReady ? 'No rent scheduled this month' : 'Loading rent…'}</Typography>}
                    </Box>
                    <Box>
                      <Typography sx={{ display: { xs: 'block', xl: 'none' }, mb: 0.5, fontSize: '0.66rem', fontWeight: 750, textTransform: 'uppercase', color: 'text.secondary' }}>Rent status</Typography>
                      {overdue > 0 && <Typography sx={{ fontSize: '0.8rem', fontWeight: 650, color: 'error.main' }}>{`${money(overdue)} overdue`}</Typography>}
                      {inGrace > 0 && <Typography sx={{ fontSize: '0.8rem', color: theme.palette.mode === 'dark' ? theme.palette.warning.light : theme.palette.warning.dark }}>{`${graceMoney.format(inGrace)} grace period`}</Typography>}
                      {overdue === 0 && inGrace === 0 && (
                        <Typography sx={{ fontSize: '0.8rem', color: 'text.secondary' }}>
                          {!rentBalance ? (rentError ? 'Rent data unavailable' : 'Loading rent…') : property.activeLeaseCount === 0 ? 'No lease' : 'Up to date'}
                        </Typography>
                      )}
                    </Box>
                    <Box>
                      <Typography sx={{ display: { xs: 'block', xl: 'none' }, mb: 0.5, fontSize: '0.66rem', fontWeight: 750, textTransform: 'uppercase', color: 'text.secondary' }}>Next rent due</Typography>
                      <Typography sx={{ fontSize: '0.8rem', color: 'text.secondary' }}>
                        {property.activeLeaseCount === 0 ? 'No lease' : rentError ? 'Rent data unavailable' : !rentReady ? 'Loading rent…' : dueDate ? format(new Date(`${dueDate}T12:00:00`), 'MMM d, yyyy') : 'No due date'}
                      </Typography>
                    </Box>
                  </Box>
                );
              })}
            </Box>
            {places.length > propertyRowLimit && (
              <Button component={RouterLink} to="/landlord/properties" fullWidth sx={{ borderTop: '1px solid', borderColor: 'divider', borderRadius: '0 0 7px 7px', py: 1.25, textTransform: 'none' }}>
                View more
              </Button>
            )}
          </Box>
        ) : <Typography color="text.secondary">No properties yet. Add one to start organizing your portfolio.</Typography>}
      </Box>
        </Box>
        <Stack spacing={3} sx={{ gridArea: 'sidebar', pt: { xs: 3, md: 4 }, pb: { xs: 1, lg: 0 }, minWidth: 0 }}>
          <OwnerNeedsAttention
            items={attentionItems}
            loading={attentionLoading || propertiesStatus === 'pending' || rentLoading || !rentReady}
            error={attentionError || propertiesStatus === 'failed' || Boolean(propertiesError) || rentError}
          />
          <OwnerQuickActions />
          <OwnerHomeSidebar />
        </Stack>
      </Box>
    </Box>
  );
}
