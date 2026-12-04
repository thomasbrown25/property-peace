import { useCallback, useEffect, useMemo, useRef, useState } from 'react';
import { Alert, alpha, Box, Button, FormControl, FormLabel, Grid, MenuItem, Select, Stack, Tab, Tabs, TextField, ToggleButton, ToggleButtonGroup, Typography, useTheme } from '@mui/material';
import { Link as RouterLink, useLocation, useSearchParams } from 'react-router-dom';

import AppIcon from 'components/AppIcon';
import PropertySelect from 'components/PropertySelect';
import { useDrawer } from 'contexts/DrawerContext';
import { useDashboardLoading } from 'contexts/DashboardLoadingContext';
import useFetchProperties from 'hooks/useFetchProperties';
import useFetchExpenses from 'hooks/useFetchExpenses';
import useFinancesMoneyData from 'hooks/useFinancesMoneyData';
import useFinancesPayments from 'hooks/useFinancesPayments';
import AccountActivityCard from 'sections/landlord/finances/AccountActivityCard';
import ActivityTab from 'sections/landlord/finances/ActivityTab';
import ExpensesTab from 'sections/landlord/finances/ExpensesTab';
import FinancesDataStatus from 'sections/landlord/finances/FinancesDataStatus';
import FinanceDetailDrawer from 'sections/landlord/finances/FinanceDetailDrawer';
import FinancesHeader from 'sections/landlord/finances/FinancesHeader';
import FinancesMetrics from 'sections/landlord/finances/FinancesMetrics';
import NeedsReviewTab from 'sections/landlord/finances/NeedsReviewTab';
import PaymentsTab from 'sections/landlord/finances/PaymentsTab';
import UpcomingTab from 'sections/landlord/finances/UpcomingTab';
import OnlinePaymentTransactions from 'sections/landlord/payments/OnlinePaymentTransactions';
import { recordTabsSx } from 'sections/landlord/property/recordTabsStyle';
import { filterControlSx, getFilterToolbarGridSx } from 'themes/filterControlStyles';
import {
  buildFinancesMoneyQuery,
  isFinancesPageLoading,
  normalizeFinancesPeriod,
  normalizeFinancesTab,
  selectFinancesExportState,
  sumCollectedThisMonth,
  updateFinancesPaymentDate,
  updateFinancesPropertyScope,
  updateFinancesActivityAccount,
  updateFinancesSearch
} from 'utils/finances';
import { buildExpenseHookFilters, maskExpenseMetricsAvailability } from 'utils/expensesTab';
import { buildFinancesPaymentRequestScope, formatPaymentDate, getAdjacentPaymentDates, maskPaymentMetricsAvailability } from 'utils/paymentsTab';

const FINANCES_TAB_LABELS = [
  ['review', 'Needs review'],
  ['activity', 'Activity'],
  ['expenses', 'Expenses'],
  ['payments', 'Payments'],
  ['upcoming', 'Upcoming']
];

const PERIOD_OPTIONS = [
  ['this-month', 'This month'],
  ['last-month', 'Last month'],
  ['ytd', 'This year'],
  ['last-year', 'Last year'],
  ['custom', 'Custom dates']
];

const ISO_DATE = /^\d{4}-\d{2}-\d{2}$/;
const ALL_PROPERTIES_SCOPE = Object.freeze({});

export default function FinancesPage() {
  const theme = useTheme();
  const drawer = useDrawer();
  const { setAccountingLoading } = useDashboardLoading();
  const location = useLocation();
  const [searchParams, setSearchParams] = useSearchParams();
  const { properties, isLoading: propertiesLoading } = useFetchProperties();
  const activeTab = normalizeFinancesTab(searchParams.get('tab'));
  const paymentView = searchParams.get('paymentView') === 'stripe' ? 'stripe' : 'ledger';
  const showStripeTransactions = activeTab === 'payments' && paymentView === 'stripe';
  const period = normalizeFinancesPeriod(searchParams.get('period'));
  const requestedPropertyId = searchParams.get('propertyId');
  const requestedUnitId = searchParams.get('unitId');
  const customFrom = searchParams.get('from') || '';
  const customTo = searchParams.get('to') || '';
  const effectiveSearchParams = useMemo(() => {
    const effective = new URLSearchParams();
    effective.set('period', period);
    if (requestedPropertyId) effective.set('propertyId', requestedPropertyId);
    if (requestedUnitId) effective.set('unitId', requestedUnitId);
    if (customFrom) effective.set('from', customFrom);
    if (customTo) effective.set('to', customTo);
    return effective;
  }, [customFrom, customTo, period, requestedPropertyId, requestedUnitId]);
  const todayUtc = new Date().toISOString().slice(0, 10);
  const scopedQuery = useMemo(() => buildFinancesMoneyQuery(effectiveSearchParams, new Date(todayUtc)), [effectiveSearchParams, todayUtc]);
  const propertyId = scopedQuery.propertyId;
  const selectedProperty = properties?.find((property) => Number(property.id) === Number(propertyId)) || null;
  const moneyData = useFinancesMoneyData(scopedQuery, drawer.financeMutationVersion);
  const paymentsData = useFinancesPayments(propertyId, scopedQuery.unitId, drawer.financeMutationVersion);
  const handlePaymentSaved = (savedPayment) => {
    paymentsData.applyEdit(savedPayment);
    drawer.notifyFinanceMutation();
  };
  const expenseFilters = useMemo(() => buildExpenseHookFilters({
    propertyId,
        unitId: scopedQuery.unitId,
        sharedFrom: scopedQuery.from,
    sharedTo: scopedQuery.to
  }), [propertyId, scopedQuery.from, scopedQuery.to, scopedQuery.unitId]);
  const expensesData = useFetchExpenses(expenseFilters, { includeTotal: false });
  const moneyScopeKey = JSON.stringify({ ...scopedQuery, mutationVersion: drawer.financeMutationVersion });
  const paymentRequestScope = buildFinancesPaymentRequestScope(propertyId, scopedQuery.unitId);
  const paymentsScopeKey = `${paymentRequestScope.key}:${drawer.financeMutationVersion ?? 0}`;
  const previousMoneyScopeRef = useRef(moneyScopeKey);
  const previousPaymentsScopeRef = useRef(paymentsScopeKey);
  const moneyScopeChanged = previousMoneyScopeRef.current !== moneyScopeKey;
  const paymentsScopeChanged = previousPaymentsScopeRef.current !== paymentsScopeKey;
  const pageLoading = isFinancesPageLoading({
    propertiesLoading,
    moneyLoading: moneyData.loading,
    moneyScopeChanged,
    paymentsLoading: paymentsData.loading,
    paymentsScopeChanged,
    expensesLoading: expensesData.loading
  });
  useEffect(() => {
    previousMoneyScopeRef.current = moneyScopeKey;
    previousPaymentsScopeRef.current = paymentsScopeKey;
  }, [moneyScopeKey, paymentsScopeKey]);
  useEffect(() => {
    setAccountingLoading(pageLoading);
  }, [pageLoading, setAccountingLoading]);
  useEffect(() => () => {
    setAccountingLoading(false);
  }, [setAccountingLoading]);

  const collectedThisMonth = useMemo(
    () => sumCollectedThisMonth(paymentsData.payments, new Date(), propertyId, scopedQuery.unitId),
    [paymentsData.payments, propertyId, scopedQuery.unitId]
  );
  const metricsOverview = useMemo(() => maskPaymentMetricsAvailability(
    maskExpenseMetricsAvailability(
      moneyData.loading || moneyScopeChanged ? null : moneyData.overview,
      expensesData.available
    ),
    !paymentsData.loading && !paymentsScopeChanged && paymentsData.available
  ), [expensesData.available, moneyData.loading, moneyData.overview, moneyScopeChanged, paymentsData.available, paymentsData.loading, paymentsScopeChanged]);
  const customRangeValid = ISO_DATE.test(customFrom) && ISO_DATE.test(customTo) && customFrom <= customTo;
  const adjacentPaymentDates = useMemo(() => getAdjacentPaymentDates(paymentsData.payments, scopedQuery), [paymentsData.payments, scopedQuery]);
  const showPaymentPeriodNotice = (activeTab === 'activity' || activeTab === 'payments') &&
    paymentsData.available && !paymentsScopeChanged && (period !== 'custom' || customRangeValid) &&
    (adjacentPaymentDates.earlier || adjacentPaymentDates.later);
  const exportRegistrationKey = `${location.key}:${activeTab}`;
  const [exportRegistration, setExportRegistration] = useState(null);
  const [selectedFinanceItem, setSelectedFinanceItem] = useState(null);

  const registerExport = useCallback((tab, registrationKey, exportState) => {
    setExportRegistration({ tab, registrationKey, exportState });
    return () => setExportRegistration((current) => (
      current?.tab === tab && current.registrationKey === registrationKey && current.exportState === exportState
        ? null
        : current
    ));
  }, []);
  const openFinanceDetail = useCallback((entry) => {
    const originalItem = moneyData.itemsResponse?.items?.find((item) => item.sourceId === entry.sourceId);
    setSelectedFinanceItem(originalItem || entry);
  }, [moneyData.itemsResponse]);
  const updateSearch = (changes) => setSearchParams(updateFinancesSearch(searchParams, changes), { replace: true });
  const setPropertyScope = (property) => setSearchParams(updateFinancesPropertyScope(searchParams, property?.id), { replace: true });
  const setTab = (tab) => updateSearch({ tab });
  const setActivityAccount = useCallback(
    (account) => {
      setSearchParams(updateFinancesActivityAccount(searchParams, account), { replace: true });
    },
    [searchParams, setSearchParams]
  );
  const setPeriod = (nextPeriod) => updateSearch({
    period: nextPeriod,
    ...(nextPeriod === 'custom' ? {} : { from: undefined, to: undefined })
  });

  const handleMetricNavigation = (metric) => {
    if (metric === 'income') updateSearch({ tab: 'payments', paymentView: undefined });
    if (metric === 'expenses') updateSearch({ tab: 'expenses' });
    if (metric === 'net-cash-flow') updateSearch({ tab: 'activity' });
    if (metric === 'collected-this-month') updateSearch({ tab: 'payments', paymentView: undefined, period: 'this-month', from: undefined, to: undefined });
  };

  const handleAccountNavigation = (account) => updateSearch({ tab: 'activity', account });
  const activityExportDisabled = moneyData.loading || moneyScopeChanged || Boolean(moneyData.itemsError);
  const registeredExportState = selectFinancesExportState(exportRegistration, activeTab, exportRegistrationKey);
  const activeExport = useMemo(() => {
    if (showStripeTransactions) {
      return { label: 'Export payments', disabled: true, disabledReason: 'Select Payment ledger to export payment records.' };
    }
    if (!registeredExportState) {
      return {
        label: 'Export',
        disabled: true,
        disabledReason: `Export is unavailable until the ${FINANCES_TAB_LABELS.find(([value]) => value === activeTab)?.[1] || 'selected'} view is ready.`
      };
    }
    if (activeTab === 'activity' && !registeredExportState.hasClientFilters) {
      return {
        label: 'Export activity',
        onExport: moneyData.exportActivity,
        busy: moneyData.exporting,
        disabled: activityExportDisabled,
        disabledReason: moneyData.loading || moneyScopeChanged ? 'Activity is still loading.' : moneyData.itemsError ? 'Activity records are unavailable.' : ''
      };
    }
    return registeredExportState;
  }, [activeTab, activityExportDisabled, moneyData.exportActivity, moneyData.exporting, moneyData.itemsError, moneyData.loading, moneyScopeChanged, registeredExportState, showStripeTransactions]);

  return (
    <Box sx={{ pb: 4 }}>
      <FinancesHeader
        onAddExpense={() => drawer.openExpenseAddDrawer()}
        onRecordPayment={() => drawer.openPaymentAddDrawer()}
        exportState={activeExport}
      />

      <Box sx={recordTabsSx}>
        <Tabs value={activeTab} onChange={(_, tab) => setTab(tab)} variant="scrollable" scrollButtons="auto" aria-label="Finances views">
          {FINANCES_TAB_LABELS.map(([value, label]) => <Tab key={value} value={value} label={label} id={`finances-${value}-tab`} aria-controls={`finances-${value}-panel`} />)}
        </Tabs>
      </Box>

      {activeTab === 'payments' && (
        <ToggleButtonGroup
          value={paymentView}
          exclusive
          size="small"
          onChange={(_event, view) => view && updateSearch({ paymentView: view === 'stripe' ? view : undefined })}
          aria-label="Payment views"
          sx={{ mb: 2.5, '& .MuiToggleButton-root': { textTransform: 'none' } }}
        >
          <ToggleButton value="ledger">Payment ledger</ToggleButton>
          <ToggleButton value="stripe">Stripe transactions</ToggleButton>
        </ToggleButtonGroup>
      )}

      {showStripeTransactions ? (
        <Box role="tabpanel" id="finances-payments-panel" aria-labelledby="finances-payments-tab">
          <OnlinePaymentTransactions />
        </Box>
      ) : (
        <>
          <Box data-testid="finance-scope-filters" sx={{ mb: 2, '& .MuiOutlinedInput-root': filterControlSx }}>
            <Box sx={{ ...getFilterToolbarGridSx(period === 'custom' ? [170, 148, 148] : [170]), maxWidth: { md: period === 'custom' ? 754 : 440 } }}>
              <PropertySelect
                width="100%"
                label="Property"
                labelAbove
                localSelectedProperty={selectedProperty || ALL_PROPERTIES_SCOPE}
                requestedPropertyId={propertyId}
                onPropertyChange={setPropertyScope}
              />
              <FormControl size="small" sx={{ gap: 0.75 }}>
                <FormLabel id="finances-period-label">Period</FormLabel>
                <Select labelId="finances-period-label" value={period} onChange={(event) => setPeriod(event.target.value)}>
                  {PERIOD_OPTIONS.map(([value, label]) => <MenuItem key={value} value={value}>{label}</MenuItem>)}
                </Select>
              </FormControl>
              {period === 'custom' && (
                <>
                  <Stack spacing={0.75}>
                    <FormLabel htmlFor="finances-date-from">From</FormLabel>
                    <TextField id="finances-date-from" size="small" type="date" value={customFrom} onChange={(event) => updateSearch({ period: 'custom', from: event.target.value })} />
                  </Stack>
                  <Stack spacing={0.75}>
                    <FormLabel htmlFor="finances-date-through">Through</FormLabel>
                    <TextField id="finances-date-through" size="small" type="date" value={customTo} onChange={(event) => updateSearch({ period: 'custom', to: event.target.value })} />
                  </Stack>
                </>
              )}
            </Box>
          </Box>

          {period === 'custom' && !customRangeValid && (
            <Alert severity="info" sx={{ mb: 2 }}>
              Enter a valid From and Through date. Until then, recorded activity for the current month through now is shown.
            </Alert>
          )}

          {showPaymentPeriodNotice && (
            <Alert severity="info" sx={{ mb: 2 }}>
              <Stack direction={{ xs: 'column', sm: 'row' }} spacing={1} alignItems={{ sm: 'center' }}>
                <span>There are recorded payments outside this period.</span>
                {[adjacentPaymentDates.earlier, adjacentPaymentDates.later].filter(Boolean).map((date) => (
                  <Button
                    key={date}
                    size="small"
                    color="inherit"
                    onClick={() => setSearchParams(updateFinancesPaymentDate(searchParams, date), { replace: true })}
                  >
                    View payments on {formatPaymentDate(date)}
                  </Button>
                ))}
              </Stack>
            </Alert>
          )}

          {!pageLoading && (
            <FinancesMetrics
              overview={metricsOverview}
              collectedThisMonth={collectedThisMonth}
              collectedThisMonthAvailable={!paymentsData.loading && !paymentsScopeChanged && paymentsData.available}
              onSelectMetric={handleMetricNavigation}
            />
          )}

          <FinancesDataStatus
            overview={moneyData.loading || moneyScopeChanged ? null : moneyData.overview}
            itemsResponse={moneyData.loading || moneyScopeChanged ? null : moneyData.itemsResponse}
            loading={moneyData.loading || moneyScopeChanged}
            overviewError={moneyData.loading || moneyScopeChanged ? '' : moneyData.overviewError}
            itemsError={moneyData.loading || moneyScopeChanged ? '' : moneyData.itemsError}
            paymentsError={paymentsData.loading || paymentsScopeChanged ? '' : paymentsData.error}
            exportError={moneyData.exportError}
            onRetry={moneyData.retry}
            onRetryPayments={paymentsData.retry}
          />

          <Grid container spacing={2}>
            <Grid size={{ xs: 12, xl: 9 }}>
              <Box
                role="tabpanel"
                id={`finances-${activeTab}-panel`}
                aria-labelledby={`finances-${activeTab}-tab`}
                sx={{ minHeight: 300 }}
              >
                {activeTab === 'review' && (
                  <NeedsReviewTab
                    items={moneyData.reviewItems}
                    partial={Boolean(moneyData.itemsResponse?.isTruncated)}
                    loadedCount={moneyData.itemsResponse?.loadedCount || 0}
                    totalCount={moneyData.itemsResponse?.totalCount || 0}
                    loading={moneyData.loading || moneyScopeChanged}
                    error={moneyData.itemsError}
                    onRetry={moneyData.retry}
                    onSelectItem={openFinanceDetail}
                    registrationKey={exportRegistrationKey}
                    registerExport={registerExport}
                  />
                )}
                {activeTab === 'activity' && (
                    <ActivityTab
                      entries={moneyData.activityEntries}
                      loading={moneyData.loading || moneyScopeChanged}
                      partial={Boolean(moneyData.itemsResponse?.isTruncated)}
                      loadedCount={moneyData.itemsResponse?.loadedCount || 0}
                      sourceTotalCount={moneyData.itemsResponse?.totalCount || 0}
                      error={moneyData.itemsError}
                      onRetry={moneyData.retry}
                      account={searchParams.get('account') || 'all'}
                      onAccountChange={setActivityAccount}
                      onSelectItem={openFinanceDetail}
                      registrationKey={exportRegistrationKey}
                      registerExport={registerExport}
                    />
                  )}
                  {activeTab === 'expenses' && (
                    <ExpensesTab
                      expenses={expensesData.expenses}
                      requestedExpenseId={searchParams.get('expenseId')}
                      onCloseRequestedExpense={() => updateSearch({ expenseId: undefined })}
                      loading={expensesData.loading}
                      error={expensesData.error}
                      onRetry={expensesData.refetch}
                      propertyId={propertyId}
                      sharedPeriod={period}
                      sharedFrom={scopedQuery.from}
                      unitId={scopedQuery.unitId}
                      sharedTo={scopedQuery.to}
                      onMutation={drawer.notifyFinanceMutation}
                      registrationKey={exportRegistrationKey}
                      registerExport={registerExport}
                    />
                  )}
                  {activeTab === 'payments' && (
                    <PaymentsTab
                      properties={properties}
                      propertyId={propertyId}
                      sharedPeriod={period}
                      sharedFrom={scopedQuery.from}
                      unitId={scopedQuery.unitId}
                      sharedTo={scopedQuery.to}
                      mutationVersion={drawer.financeMutationVersion}
                      onMutation={drawer.notifyFinanceMutation}
                      onPaymentSaved={handlePaymentSaved}
                      registrationKey={exportRegistrationKey}
                      registerExport={registerExport}
                      payments={paymentsData.payments}
                      hasPaymentsSnapshot={paymentsData.hasPaymentsSnapshot}
                      loading={(paymentsData.loading || paymentsScopeChanged) && !paymentsData.hasPaymentsSnapshot}
                      refreshing={(paymentsData.loading || paymentsScopeChanged) && paymentsData.hasPaymentsSnapshot}
                      error={paymentsScopeChanged ? '' : paymentsData.error}
                      onRetry={paymentsData.retry}
                    />
                  )}
                  {activeTab === 'upcoming' && (
                    <UpcomingTab
                      propertyId={propertyId}
                      mutationVersion={drawer.financeMutationVersion}
                      onMutation={drawer.notifyFinanceMutation}
                      registrationKey={exportRegistrationKey}
                      registerExport={registerExport}
                    />
                )}
              </Box>
            </Grid>

            <Grid size={{ xs: 12, xl: 3 }}>
              <Stack spacing={2}>
                <AccountActivityCard
                  accounts={moneyData.accountActivity}
                  partial={Boolean(moneyData.itemsResponse?.isTruncated)}
                  loadedCount={moneyData.itemsResponse?.loadedCount || 0}
                  totalCount={moneyData.itemsResponse?.totalCount || 0}
                  available={!moneyData.loading && !moneyScopeChanged && !moneyData.itemsError && moneyData.clientDerivationsAvailable}
                  loading={moneyData.loading || moneyScopeChanged}
                  onSelectAccount={handleAccountNavigation}
                />

                <Box sx={{ p: 2, bgcolor: alpha(theme.palette.success.main, theme.palette.mode === 'dark' ? 0.1 : 0.045), border: `1px solid ${alpha(theme.palette.success.main, 0.2)}`, borderRadius: 3 }}>
                  <Typography fontWeight={750}>Keep records tax-ready</Typography>
                  <Typography sx={{ mt: 0.6, fontSize: '0.78rem', color: 'text.secondary', lineHeight: 1.55 }}>
                    Attach receipts while the details are fresh, and mark deductible expenses so reports need less cleanup later.
                  </Typography>
                  <Button component={RouterLink} to="/landlord/accounting/tax-center" size="small" startIcon={<AppIcon name="reports" />} sx={{ mt: 1.2, px: 0, textTransform: 'none' }}>
                    Open Tax Center
                  </Button>
                </Box>
              </Stack>
            </Grid>
          </Grid>
        </>
      )}

      <FinanceDetailDrawer item={selectedFinanceItem} onClose={() => setSelectedFinanceItem(null)} />
    </Box>
  );
}
