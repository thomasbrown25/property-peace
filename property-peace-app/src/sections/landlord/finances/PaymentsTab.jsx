import { financeGridColumns, getFinanceTableStyles } from './financeTableStyles';
import { useCallback, useEffect, useLayoutEffect, useMemo, useRef, useState } from 'react';
import PropTypes from 'prop-types';
import { CSVLink } from 'react-csv';
import useSWR from 'swr';
import {
  Alert,
  alpha,
  Avatar,
  Box,
  Button,
  CircularProgress,
  Dialog,
  DialogActions,
  DialogContent,
  DialogContentText,
  DialogTitle,
  Pagination,
  FormControl,
  FormLabel,
  MenuItem,
  Select,
  Stack,
  Typography,
  useTheme
} from '@mui/material';

import AppIcon from 'components/AppIcon';
import { openSnackbar } from 'api/snackbar';
import PaymentEditDrawer from 'components/drawers/PaymentEditDrawer';
import TransactionFilterToolbar from 'components/filters/TransactionFilterToolbar';
import { useDrawer } from 'contexts/DrawerContext';
import { useOrganization } from 'contexts/OrganizationContext';
import axiosServices from 'utils/axios';
import {
  buildPaymentCsvRows,
  getPaymentAmount,
  getPaymentId,
  readPayment,
  selectPaymentsPage
} from 'utils/paymentsTab';
import PaymentRow from './PaymentRow';
import LeaseChargeList from 'components/payments/LeaseChargeList';
import { leaseChargeOptions, readChargesResponse, readLeaseRentBalance, refreshLeaseBalances } from 'utils/leaseCharges';

const PAGE_SIZE = 10;
const PAYMENT_SORT_OPTIONS = [
  { value: 'newest', label: 'Newest first' },
  { value: 'oldest', label: 'Oldest first' },
  { value: 'amount-high', label: 'Amount: high' },
  { value: 'amount-low', label: 'Amount: low' },
  { value: 'property', label: 'Property' }
];
const TYPE_OPTIONS = [
  { value: 'all', label: 'All types' },
  { value: 'rent', label: 'Rent' },
  { value: 'fee', label: 'Fees' },
  { value: 'deposit', label: 'Deposits' }
];
const STATUS_OPTIONS = [
  { value: 'all', label: 'All statuses' },
  { value: 'completed', label: 'Completed' },
  { value: 'processing', label: 'Processing' },
  { value: 'attention', label: 'Needs attention' },
  { value: 'failed', label: 'Failed' },
  { value: 'disputed', label: 'Disputed' },
  { value: 'canceled', label: 'Canceled' }
];
const SOURCE_OPTIONS = [
  { value: 'all', label: 'All sources' },
  { value: 'online', label: 'Online' },
  { value: 'manual', label: 'Manual' }
];
const SHARED_PERIOD_LABELS = {
  'this-month': 'This month',
  'last-month': 'Last month',
  ytd: 'This year',
  'last-year': 'Last year',
  custom: 'Custom dates'
};
const keepSharedPeriod = () => undefined;
const money = new Intl.NumberFormat('en-US', { style: 'currency', currency: 'USD', maximumFractionDigits: 2 });

const errorMessage = (error) => {
  if (Array.isArray(error)) return error.join(' ');
  if (typeof error === 'string') return error;
  if (error?.message) return error.message;
  return error ? 'The payment request failed.' : '';
};

const fetchLeaseCharges = async ([, organizationId, leaseId]) => {
  const { data } = await axiosServices.get(`/api/payment/${leaseId}/charges`, {
    headers: { 'X-Organization-Id': String(organizationId), 'Cache-Control': 'no-cache, no-store' }
  });
  return readChargesResponse(data);
};

const fetchRentBalance = async ([, organizationId, leaseId, propertyId]) => {
  const { data } = await axiosServices.get('/api/rent-collection', {
    headers: { 'X-Organization-Id': String(organizationId), 'Cache-Control': 'no-cache, no-store' },
    params: { propertyId, leaseId }
  });
  return readLeaseRentBalance(data, leaseId);
};

export default function PaymentsTab({
  properties,
  propertyId,
  unitId,
  sharedPeriod,
  sharedFrom,
  sharedTo,
  mutationVersion,
  onMutation,
  onPaymentSaved,
  registrationKey,
  registerExport,
  payments = [],
  hasPaymentsSnapshot,
  loading,
  refreshing,
  error,
  onRetry
}) {
  const theme = useTheme();
  const tableStyles = getFinanceTableStyles(theme);
  const drawer = useDrawer();
  const { currentOrganization } = useOrganization();
  const organizationId = currentOrganization?.id ?? currentOrganization?.Id;
  const csvLinkRef = useRef(null);
  const scopeKey = `${propertyId ?? 'all'}:${unitId ?? 'all'}:${sharedFrom || ''}:${sharedTo || ''}`;
  const previousScopeKeyRef = useRef(scopeKey);
  const [search, setSearch] = useState('');
  const [type, setType] = useState('all');
  const [status, setStatus] = useState('all');
  const [source, setSource] = useState('all');
  const [sort, setSort] = useState('newest');
  const [page, setPage] = useState(1);
  const [editPayment, setEditPayment] = useState(null);
  const [deleteTarget, setDeleteTarget] = useState(null);
  const [deleting, setDeleting] = useState(false);
  const leaseOptions = useMemo(() => leaseChargeOptions(properties, propertyId, unitId), [properties, propertyId, unitId]);
  const [chargeLeaseId, setChargeLeaseId] = useState(null);
  const selectedLease = leaseOptions.find((lease) => String(lease.id) === String(chargeLeaseId)) ?? leaseOptions[0];
  const balanceScope = selectedLease && organizationId ? [organizationId, selectedLease.id, selectedLease.propertyId, mutationVersion] : null;
  const rentKey = balanceScope && ['finances-lease-rent', ...balanceScope];
  const chargesKey = balanceScope && ['finances-lease-charges', ...balanceScope];
  const { data: charges = [], error: chargesError, isLoading: chargesLoading, isValidating: chargesRefreshing, mutate: refreshCharges } =
    useSWR(chargesKey, fetchLeaseCharges, { revalidateOnFocus: false });
  const { data: rentBalance, error: rentError, isLoading: rentLoading, isValidating: rentRefreshing, mutate: refreshRent } =
    useSWR(rentKey, fetchRentBalance, { revalidateOnFocus: false });

  const refreshBalances = balanceScope ? () => refreshLeaseBalances(
    refreshRent(() => fetchRentBalance(rentKey), { revalidate: false }),
    refreshCharges(() => fetchLeaseCharges(chargesKey), { revalidate: false })
  ) : undefined;

  const scopeChanged = previousScopeKeyRef.current !== scopeKey;
  const requestedPage = scopeChanged ? 1 : page;
  const selection = useMemo(() => selectPaymentsPage(payments, {
    propertyId,
        unitId,
        from: sharedFrom,
    to: sharedTo,
    search,
    type,
    status,
    source,
    sort,
    page: requestedPage,
    pageSize: PAGE_SIZE
  }), [payments, propertyId, requestedPage, search, sharedFrom, sharedTo, sort, source, status, type, unitId]);
  const { filteredPayments, totalCount, totalPages, visiblePayments } = selection;

  useEffect(() => {
    if (scopeChanged) {
      previousScopeKeyRef.current = scopeKey;
      if (page !== 1) setPage(1);
      return;
    }
    if (selection.page !== page) setPage(selection.page);
  }, [page, scopeChanged, scopeKey, selection.page]);

  const changeSearch = useCallback((value) => { setSearch(value); setPage(1); }, []);
  const changeType = useCallback((value) => { setType(value); setPage(1); }, []);
  const changeStatus = useCallback((value) => { setStatus(value); setPage(1); }, []);
  const changeSource = useCallback((value) => { setSource(value); setPage(1); }, []);
  const changeSort = useCallback((value) => { setSort(value); setPage(1); }, []);
  const hasClientFilters = Boolean(search.trim()) || type !== 'all' || status !== 'all' || source !== 'all' || sort !== 'newest';
  const csvRows = useMemo(() => buildPaymentCsvRows(filteredPayments), [filteredPayments]);
  const exportFilteredRows = useCallback(() => csvLinkRef.current?.link?.click(), []);
  const exportState = useMemo(() => ({
    label: 'Export payments',
    onExport: exportFilteredRows,
    disabled: loading || refreshing || Boolean(error) || filteredPayments.length === 0,
    disabledReason: loading || refreshing
      ? 'Payments are still loading.'
      : error
        ? 'Payment records are unavailable.'
        : filteredPayments.length === 0
          ? 'There are no payments to export.'
          : ''
  }), [error, exportFilteredRows, filteredPayments.length, loading, refreshing]);
  useLayoutEffect(() => registerExport('payments', registrationKey, exportState), [exportState, registerExport, registrationKey]);

  const sharedPeriodOptions = useMemo(() => [{
    value: 'shared',
    label: `Shared: ${SHARED_PERIOD_LABELS[sharedPeriod] || 'Selected dates'}`
  }], [sharedPeriod]);
  const propertyScopeControl = (
    <Box
      aria-label="Property scope"
      sx={{ minHeight: 32, px: 1.4, display: 'flex', alignItems: 'center', bgcolor: 'background.paper', border: `1px solid ${theme.palette.divider}`, borderRadius: 1.75 }}
    >
      <Typography noWrap sx={{ fontSize: '0.82rem', color: 'text.secondary' }}>
        {propertyId ? `Selected property (${propertyId})` : 'All properties'}
      </Typography>
    </Box>
  );
  const filterFields = [
    { key: 'type', label: 'Payment type', value: type, defaultValue: 'all', onChange: changeType, options: TYPE_OPTIONS },
    { key: 'status', label: 'Payment status', value: status, defaultValue: 'all', onChange: changeStatus, options: STATUS_OPTIONS },
    { key: 'source', label: 'Payment source', value: source, defaultValue: 'all', onChange: changeSource, options: SOURCE_OPTIONS }
  ];
  const activeChips = [
    ...(type !== 'all' ? [{ key: 'type', label: TYPE_OPTIONS.find((option) => option.value === type)?.label || type, onDelete: () => changeType('all') }] : []),
    ...(status !== 'all' ? [{ key: 'status', label: STATUS_OPTIONS.find((option) => option.value === status)?.label || status, onDelete: () => changeStatus('all') }] : []),
    ...(source !== 'all' ? [{ key: 'source', label: SOURCE_OPTIONS.find((option) => option.value === source)?.label || source, onDelete: () => changeSource('all') }] : []),
    ...(sort !== 'newest' ? [{ key: 'sort', label: PAYMENT_SORT_OPTIONS.find((option) => option.value === sort)?.label || sort, onDelete: () => changeSort('newest') }] : [])
  ];
  const clearFilters = useCallback(() => {
    setSearch('');
    setType('all');
    setStatus('all');
    setSource('all');
    setSort('newest');
    setPage(1);
  }, []);

  const confirmDelete = async () => {
    const paymentId = getPaymentId(deleteTarget);
    if (!paymentId) return;
    try {
      setDeleting(true);
      await axiosServices.delete(`/api/payment/${paymentId}`);
      setDeleteTarget(null);
      onMutation();
      openSnackbar({ open: true, message: 'Payment deleted successfully.', variant: 'alert', alert: { color: 'success' } });
    } catch (deleteError) {
      openSnackbar({
        open: true,
        message: deleteError?.response?.data?.message || deleteError?.response?.data?.Message || deleteError?.response?.data || 'Failed to delete payment.',
        variant: 'alert',
        alert: { color: 'error' }
      });
    } finally {
      setDeleting(false);
    }
  };

  return (
    <Box>
      <Box sx={{ mb: 2 }}>
        <Typography variant="h6" sx={{ mb: 0.5 }}>Lease charges</Typography>
        <Typography variant="body2" color="text.secondary" sx={{ mb: 1.5 }}>
          View balances and partial payment activity by lease. The payment ledger below remains separately searchable and exportable.
        </Typography>
        {leaseOptions.length ? <>
          <FormControl size="small" sx={{ minWidth: { xs: '100%', sm: 280 }, mb: 2, gap: 0.75 }}>
            <FormLabel id="charge-lease-label">Lease for charges</FormLabel>
            <Select labelId="charge-lease-label" value={selectedLease?.id ?? ''}
              onChange={(event) => setChargeLeaseId(event.target.value)}>
              {leaseOptions.map((lease) => <MenuItem key={lease.id} value={lease.id}>{lease.label}</MenuItem>)}
            </Select>
          </FormControl>
          <LeaseChargeList
            key={balanceScope?.join(':')}
            charges={chargesError ? [] : charges}
            rentBalance={rentError ? null : rentBalance}
            rentBalanceLoading={rentLoading}
            rentBalanceError={Boolean(rentError)}
            loading={chargesLoading}
            error={chargesError ? 'Fees and deposits could not be loaded.' : ''}
            refreshing={rentRefreshing || chargesRefreshing}
            onRetry={refreshBalances}
          />
        </> : <Alert severity="info">No leases are available in this property and unit scope.</Alert>}
      </Box>
      <CSVLink
        ref={csvLinkRef}
        data={csvRows}
        filename={`finances-payments-${new Date().toISOString().slice(0, 10)}.csv`}
        style={{ display: 'none' }}
        tabIndex={-1}
        aria-hidden="true"
      />

      <Box data-testid="finance-payment-filters" sx={{ mb: 2 }}>
        <TransactionFilterToolbar
          search={search}
          onSearchChange={changeSearch}
          searchPlaceholder="Search tenant, reference, property, unit, or method"
          propertyControl={propertyScopeControl}
          searchLabel="Search payments"
          period="shared"
          onPeriodChange={keepSharedPeriod}
          periodOptions={sharedPeriodOptions}
          sort={sort}
          onSortChange={changeSort}
          sortOptions={PAYMENT_SORT_OPTIONS}
          filters={filterFields}
          activeChips={activeChips}
          onClearAll={clearFilters}
          resultSummary={!loading && !error ? `${totalCount} ${totalCount === 1 ? 'payment' : 'payments'} match this view` : undefined}
        />
      </Box>

      <Box
        data-testid="finance-payment-table"
        sx={{ ...tableStyles.container, minHeight: 300 }}
      >
      {refreshing && <Typography role="status" variant="body2" color="text.secondary" sx={{ px: 2, py: 1 }}>
        Updating payment records…
      </Typography>}
      {!loading && error && (
        <Box sx={{ p: 2 }}>
          <Alert severity="warning" action={<Button color="inherit" onClick={onRetry}>Try again</Button>}>
            <Typography fontWeight={700}>
              {hasPaymentsSnapshot ? 'Payment records could not be refreshed' : 'Payment records could not be loaded'}
            </Typography>
            {hasPaymentsSnapshot ? 'Showing the last loaded records. ' : ''}{errorMessage(error)}
          </Alert>
        </Box>
      )}
      {loading ? (
        <Box role="status" aria-live="polite" aria-label="Loading payment records" sx={{ minHeight: 280, display: 'grid', placeItems: 'center' }}>
          <CircularProgress />
        </Box>
      ) : error && !hasPaymentsSnapshot ? null : visiblePayments.length === 0 ? (
        <Box role="status" aria-live="polite" sx={{ px: 3, py: 7, textAlign: 'center' }}>
          <Avatar sx={{ width: 52, height: 52, mx: 'auto', bgcolor: alpha(theme.palette.success.main, 0.1), color: 'success.main' }}><AppIcon name="dollarCircle" /></Avatar>
          <Typography variant="h6" sx={{ mt: 1.5 }}>
            {selection.unfilteredCount > 0 ? 'No payments match this view' : 'No payments in this period'}
          </Typography>
          <Typography color="text.secondary" sx={{ mt: 0.6, fontSize: '0.84rem' }}>
            {selection.unfilteredCount > 0 ? 'Clear or adjust the filters to see more payment records.' : 'Record your first payment to start building a clean collection history.'}
          </Typography>
          {hasClientFilters && selection.unfilteredCount > 0 ? (
            <Button onClick={clearFilters} sx={{ mt: 1.5, textTransform: 'none' }}>Clear filters</Button>
          ) : (
            <Button variant="contained" color="success" startIcon={<AppIcon name="add" />} onClick={() => drawer.openPaymentAddDrawer()} sx={{ mt: 2, textTransform: 'none' }}>
              Record payment
            </Button>
          )}
        </Box>
      ) : (
        <>
          <Box sx={{ ...tableStyles.header, gridTemplateColumns: financeGridColumns.payments }}>
            {['Payment', 'Property & type', 'Date & status', 'Amount', ''].map((label, index) => (
              <Typography key={`${label}-${index}`} sx={{ ...tableStyles.heading, textAlign: index === 3 ? 'right' : 'left' }}>{label}</Typography>
            ))}
          </Box>
          {visiblePayments.map((payment) => (
            <PaymentRow key={getPaymentId(payment)} payment={payment} onEdit={setEditPayment} onDelete={setDeleteTarget} />
          ))}
        </>
      )}

      {!loading && totalPages > 1 && (
        <Stack direction={{ xs: 'column', sm: 'row' }} spacing={1.5} justifyContent="space-between" alignItems="center" sx={{ p: 2, borderTop: `1px solid ${alpha(theme.palette.divider, 0.14)}` }}>
          <Typography sx={{ fontSize: '0.78rem', color: 'text.secondary' }}>
            Showing {(selection.page - 1) * PAGE_SIZE + 1}–{Math.min(selection.page * PAGE_SIZE, totalCount)} of {totalCount}
          </Typography>
          <Pagination count={totalPages} page={selection.page} onChange={(_, value) => setPage(value)} size="small" color="primary" aria-label="Payment pages" />
        </Stack>
      )}
      </Box>

      <PaymentEditDrawer
        payment={editPayment}
        open={Boolean(editPayment)}
        onClose={() => setEditPayment(null)}
        onUpdateSuccess={onPaymentSaved}
      />
      <Dialog open={Boolean(deleteTarget)} onClose={() => setDeleteTarget(null)} maxWidth="sm" fullWidth>
        <DialogTitle>Delete payment</DialogTitle>
        <DialogContent>
          <DialogContentText>
            Delete this payment record? This action cannot be undone and may affect the lease balance and accounting ledger.
            {deleteTarget && (
              <Box component="span" sx={{ display: 'block', mt: 2, fontWeight: 650, color: 'text.primary' }}>
                {money.format(getPaymentAmount(deleteTarget))} · {readPayment(deleteTarget, 'tenantName', 'TenantName') || 'Payment record'}
              </Box>
            )}
          </DialogContentText>
        </DialogContent>
        <DialogActions>
          <Button onClick={() => setDeleteTarget(null)} disabled={deleting} sx={{ textTransform: 'none' }}>Cancel</Button>
          <Button onClick={confirmDelete} variant="contained" color="error" disabled={deleting} sx={{ textTransform: 'none' }}>
            {deleting ? 'Deleting…' : 'Delete payment'}
          </Button>
        </DialogActions>
      </Dialog>
    </Box>
  );
}

PaymentsTab.propTypes = {
  properties: PropTypes.arrayOf(PropTypes.object),
  propertyId: PropTypes.oneOfType([PropTypes.number, PropTypes.string]),
  sharedPeriod: PropTypes.string.isRequired,
  unitId: PropTypes.oneOfType([PropTypes.number, PropTypes.string]),
  sharedFrom: PropTypes.string.isRequired,
  sharedTo: PropTypes.string.isRequired,
  mutationVersion: PropTypes.number,
  onMutation: PropTypes.func.isRequired,
  onPaymentSaved: PropTypes.func.isRequired,
  registrationKey: PropTypes.string.isRequired,
  registerExport: PropTypes.func.isRequired,
  payments: PropTypes.arrayOf(PropTypes.object).isRequired,
  hasPaymentsSnapshot: PropTypes.bool.isRequired,
  loading: PropTypes.bool.isRequired,
  refreshing: PropTypes.bool,
  error: PropTypes.oneOfType([PropTypes.string, PropTypes.array, PropTypes.object]),
  onRetry: PropTypes.func.isRequired
};
