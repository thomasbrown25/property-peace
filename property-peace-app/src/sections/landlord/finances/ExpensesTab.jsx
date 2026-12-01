import { financeGridColumns, getFinanceTableStyles } from './financeTableStyles';
import { useCallback, useEffect, useLayoutEffect, useMemo, useRef, useState } from 'react';
import PropTypes from 'prop-types';
import { useDispatch } from 'react-redux';
import { CSVLink } from 'react-csv';
import { Alert, alpha, Avatar, Box, Button, CircularProgress, Pagination, Stack, Typography, useMediaQuery, useTheme } from '@mui/material';

import AppIcon from 'components/AppIcon';
import { openSnackbar } from 'api/snackbar';
import { getExpenseById } from 'api/expense';
import { useOrganization } from 'contexts/OrganizationContext';
import ConfirmationDialog from 'components/dialogs/ConfirmationDialog';
import ExpenseEditDrawer from 'components/expense/ExpenseEditDrawer';
import TransactionFilterToolbar from 'components/filters/TransactionFilterToolbar';
import { deleteExpenseAction, updateExpenseAction } from 'store/expense/expense.action';
import {
  buildExpenseCsvRows,
  getExpenseAmount,
  getExpenseId,
  readExpense,
  selectExpensesPage
} from 'utils/expensesTab';
import ExpenseRow from './ExpenseRow';

const PAGE_SIZE = 10;
const EXPENSE_CATEGORIES = [
  'Repairs', 'Maintenance', 'Utilities', 'HOA', 'Insurance', 'Taxes', 'Landscaping', 'Cleaning',
  'Advertising', 'Legal', 'Accounting', 'Property Management', 'Capital Improvements', 'Supplies', 'Other'
];
const EXPENSE_SORT_OPTIONS = [
  { value: 'newest', label: 'Newest first' },
  { value: 'oldest', label: 'Oldest first' },
  { value: 'amount-high', label: 'Amount: high' },
  { value: 'amount-low', label: 'Amount: low' },
  { value: 'category', label: 'Category' }
];
const STATUS_OPTIONS = [
  { value: 'all', label: 'All records' },
  { value: 'paid', label: 'Paid' },
  { value: 'unpaid', label: 'Unpaid' },
  { value: 'tax', label: 'Tax deductible' },
  { value: 'missing-receipt', label: 'Missing receipt' }
];
const SHARED_PERIOD_LABELS = {
  'this-month': 'This month',
  'last-month': 'Last month',
  ytd: 'This year',
  'last-year': 'Last year',
  custom: 'Custom dates'
};
const keepSharedPeriod = () => undefined;

export default function ExpensesTab({
  expenses = [],
  requestedExpenseId,
  onCloseRequestedExpense,
  loading,
  error,
  onRetry,
  propertyId,
  unitId,
  sharedPeriod,
  sharedFrom,
  sharedTo,
  onMutation,
  registrationKey,
  registerExport
}) {
  const dispatch = useDispatch();
  const theme = useTheme();
  const tableStyles = getFinanceTableStyles(theme);
  const mobile = useMediaQuery(theme.breakpoints.down('md'));
  const csvLinkRef = useRef(null);
  const scopeKey = `${propertyId ?? 'all'}:${unitId ?? 'all'}:${sharedFrom || ''}:${sharedTo || ''}`;
  const previousScopeKeyRef = useRef(scopeKey);
  const [search, setSearch] = useState('');
  const [category, setCategory] = useState('all');
  const [status, setStatus] = useState('all');
  const [sort, setSort] = useState('newest');
  const [page, setPage] = useState(1);
  const [editExpense, setEditExpense] = useState(null);
  const [linkedExpense, setLinkedExpense] = useState(null);
  const { currentOrganization } = useOrganization();
  const organizationId = currentOrganization?.id ?? currentOrganization?.Id;
  const linkedId = /^[1-9]\d*$/.test(String(requestedExpenseId ?? '')) ? String(requestedExpenseId) : null;
  const linkedKey = linkedId && organizationId ? `${organizationId}:${linkedId}:${propertyId ?? ''}:${unitId ?? ''}` : null;
  const activeLinkedExpense = linkedKey && linkedExpense?.key === linkedKey ? linkedExpense : null;
  const closeExpense = () => {
    if (linkedId) onCloseRequestedExpense?.();
    setEditExpense(null);
  };
  const [deleteTarget, setDeleteTarget] = useState(null);

  useEffect(() => {
    if (!linkedKey) return;
    let current = true;
    getExpenseById(linkedId).then((response) => {
      const expense = response.data ?? response.Data;
      if (!expense || String(getExpenseId(expense)) !== linkedId ||
        propertyId && String(readExpense(expense, 'propertyId', 'PropertyId')) !== String(propertyId) ||
        unitId && String(readExpense(expense, 'unitId', 'UnitId')) !== String(unitId)) throw new Error('Expense unavailable');
      if (current) setLinkedExpense({ key: linkedKey, expense });
    }).catch(() => {
      if (current) setLinkedExpense({ key: linkedKey, error: 'This expense isn’t available in the current workspace or filters.' });
    });
    return () => { current = false; };
  }, [linkedKey, linkedId, propertyId, unitId]);

  const scopeChanged = previousScopeKeyRef.current !== scopeKey;
  const requestedPage = scopeChanged ? 1 : page;
  const selection = useMemo(() => selectExpensesPage(expenses, {
    propertyId,
        unitId,
        from: sharedFrom,
    to: sharedTo,
    search,
    category,
    status,
    sort,
    page: requestedPage,
    pageSize: PAGE_SIZE
  }), [category, expenses, propertyId, requestedPage, search, sharedFrom, sharedTo, sort, status, unitId]);
  const { filteredExpenses, totalCount, totalPages, visibleExpenses } = selection;

  useEffect(() => {
    if (scopeChanged) {
      previousScopeKeyRef.current = scopeKey;
      if (page !== 1) setPage(1);
      return;
    }
    if (selection.page !== page) setPage(selection.page);
  }, [page, scopeChanged, scopeKey, selection.page]);

  const changeSearch = useCallback((value) => {
    setSearch(value);
    setPage(1);
  }, []);
  const changeCategory = useCallback((value) => {
    setCategory(value);
    setPage(1);
  }, []);
  const changeStatus = useCallback((value) => {
    setStatus(value);
    setPage(1);
  }, []);
  const changeSort = useCallback((value) => {
    setSort(value);
    setPage(1);
  }, []);
  const hasClientFilters = Boolean(search.trim()) || category !== 'all' || status !== 'all' || sort !== 'newest';
  const csvRows = useMemo(() => buildExpenseCsvRows(filteredExpenses), [filteredExpenses]);
  const exportFilteredRows = useCallback(() => csvLinkRef.current?.link?.click(), []);
  const exportState = useMemo(() => ({
    label: 'Export expenses',
    onExport: exportFilteredRows,
    disabled: loading || Boolean(error) || filteredExpenses.length === 0,
    disabledReason: loading
      ? 'Expenses are still loading.'
      : error
        ? 'Expense records are unavailable.'
        : filteredExpenses.length === 0
          ? 'There are no expenses to export.'
          : ''
  }), [error, exportFilteredRows, filteredExpenses.length, loading]);
  useLayoutEffect(() => registerExport('expenses', registrationKey, exportState), [exportState, registerExport, registrationKey]);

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
    {
      key: 'category',
      label: 'Category',
      value: category,
      defaultValue: 'all',
      onChange: changeCategory,
      options: [{ value: 'all', label: 'All categories' }, ...EXPENSE_CATEGORIES.map((item) => ({ value: item, label: item }))]
    },
    {
      key: 'status',
      label: 'Record status',
      value: status,
      defaultValue: 'all',
      onChange: changeStatus,
      options: STATUS_OPTIONS
    }
  ];
  const activeChips = [
    ...(category !== 'all' ? [{ key: 'category', label: category, onDelete: () => changeCategory('all') }] : []),
    ...(status !== 'all' ? [{ key: 'status', label: STATUS_OPTIONS.find((option) => option.value === status)?.label || status, onDelete: () => changeStatus('all') }] : []),
    ...(sort !== 'newest' ? [{ key: 'sort', label: EXPENSE_SORT_OPTIONS.find((option) => option.value === sort)?.label || sort, onDelete: () => changeSort('newest') }] : [])
  ];
  const clearFilters = useCallback(() => {
    setSearch('');
    setCategory('all');
    setStatus('all');
    setSort('newest');
    setPage(1);
  }, []);

  const markExpensePaid = async (expense) => {
    try {
      const id = getExpenseId(expense);
      await dispatch(updateExpenseAction(id, {
        ...expense,
        id,
        propertyId: readExpense(expense, 'propertyId', 'PropertyId'),
        unitId: readExpense(expense, 'unitId', 'UnitId') || null,
        name: readExpense(expense, 'name', 'Name') || '',
        category: readExpense(expense, 'category', 'Category') || 'Other',
        amount: getExpenseAmount(expense),
        expenseDate: readExpense(expense, 'expenseDate', 'ExpenseDate'),
        isPaid: true,
        paidDate: new Date().toISOString()
      }));
      onMutation();
      openSnackbar({ open: true, message: 'Expense marked as paid', variant: 'alert', alert: { color: 'success' } });
    } catch (markError) {
      openSnackbar({ open: true, message: markError?.response?.data?.message || 'Failed to mark expense as paid', variant: 'alert', alert: { color: 'error' } });
    }
  };

  const confirmDelete = async () => {
    if (!deleteTarget) return;
    try {
      await dispatch(deleteExpenseAction(getExpenseId(deleteTarget)));
      setDeleteTarget(null);
      onMutation();
      openSnackbar({ open: true, message: 'Expense deleted', variant: 'alert', alert: { color: 'success' } });
    } catch (deleteError) {
      openSnackbar({ open: true, message: deleteError?.response?.data?.message || 'Failed to delete expense', variant: 'alert', alert: { color: 'error' } });
    }
  };

  const handleEditSuccess = useCallback(() => {
    setEditExpense(null);
    onMutation();
  }, [onMutation]);
  const errorText = Array.isArray(error) ? error.join(' ') : typeof error === 'string' ? error : error ? 'The expense request failed.' : '';

  return (
    <Box>
      <CSVLink
        ref={csvLinkRef}
        data={csvRows}
        filename={`finances-expenses-${new Date().toISOString().slice(0, 10)}.csv`}
        style={{ display: 'none' }}
        tabIndex={-1}
        aria-hidden="true"
      />

      <Box data-testid="finance-expense-filters" sx={{ mb: 2 }}>
        <TransactionFilterToolbar
          search={search}
          onSearchChange={changeSearch}
          searchPlaceholder="Search name, vendor, category, or property"
          propertyControl={propertyScopeControl}
          searchLabel="Search expenses"
          period="shared"
          onPeriodChange={keepSharedPeriod}
          periodOptions={sharedPeriodOptions}
          sort={sort}
          onSortChange={changeSort}
          sortOptions={EXPENSE_SORT_OPTIONS}
          filters={filterFields}
          activeChips={activeChips}
          onClearAll={clearFilters}
          resultSummary={!loading && !error
            ? `${totalCount} ${totalCount === 1 ? 'expense' : 'expenses'} match this view`
            : undefined}
        />
      </Box>

      <Box
        data-testid="finance-expense-table"
        sx={{ ...tableStyles.container, minHeight: 300 }}
      >
      {loading ? (
        <Box role="status" aria-live="polite" aria-label="Loading expense records" sx={{ minHeight: 280, display: 'grid', placeItems: 'center' }}>
          <CircularProgress />
        </Box>
      ) : error ? (
        <Box sx={{ p: 2 }}>
          <Alert
            severity="warning"
            action={<Button color="inherit" onClick={onRetry}>Try again</Button>}
          >
            <Typography fontWeight={700}>Expense records could not be loaded</Typography>
            {errorText} This is not confirmation that there are no expenses in the selected scope.
          </Alert>
        </Box>
      ) : visibleExpenses.length === 0 ? (
        <Box role="status" aria-live="polite" sx={{ px: 3, py: 7, textAlign: 'center' }}>
          <Avatar sx={{ width: 52, height: 52, mx: 'auto', bgcolor: alpha(theme.palette.primary.main, 0.1), color: 'primary.main' }}><AppIcon name="dollarCircle" /></Avatar>
          <Typography variant="h6" sx={{ mt: 1.5 }}>{hasClientFilters ? 'No expenses match this view' : 'No expenses in this period'}</Typography>
          <Typography color="text.secondary" sx={{ mt: 0.6, fontSize: '0.84rem' }}>
            {hasClientFilters ? 'Clear or adjust the filters to see more records.' : 'Use the Add menu above to record the first expense in this scope.'}
          </Typography>
          {hasClientFilters && <Button onClick={clearFilters} sx={{ mt: 1.5, textTransform: 'none' }}>Clear filters</Button>}
        </Box>
      ) : (
        <>
          {!mobile && (
            <Box sx={{ ...tableStyles.header, gridTemplateColumns: financeGridColumns.expenses }}>
              {['Expense', 'Property', 'Date & status', 'Amount', ''].map((label, index) => <Typography key={`${label}-${index}`} sx={{ ...tableStyles.heading, textAlign: index === 3 ? 'right' : 'left' }}>{label}</Typography>)}
            </Box>
          )}
          {visibleExpenses.map((expense) => (
            <ExpenseRow
              key={getExpenseId(expense)}
              expense={expense}
              onEdit={setEditExpense}
              onMarkPaid={markExpensePaid}
              onDelete={setDeleteTarget}
            />
          ))}
        </>
      )}

      {!loading && !error && totalPages > 1 && (
        <Stack direction={{ xs: 'column', sm: 'row' }} spacing={1.5} justifyContent="space-between" alignItems="center" sx={{ p: 2, borderTop: `1px solid ${alpha(theme.palette.divider, 0.14)}` }}>
          <Typography sx={{ fontSize: '0.78rem', color: 'text.secondary' }}>
            Showing {(selection.page - 1) * PAGE_SIZE + 1}–{Math.min(selection.page * PAGE_SIZE, totalCount)} of {totalCount}
          </Typography>
          <Pagination count={totalPages} page={selection.page} onChange={(_, value) => setPage(value)} size="small" color="primary" aria-label="Expense pages" />
        </Stack>
      )}
      </Box>

      {activeLinkedExpense?.error && <Alert severity="warning" onClose={closeExpense}>{activeLinkedExpense.error}</Alert>}
      <ExpenseEditDrawer open={Boolean(editExpense || activeLinkedExpense?.expense)}
        expense={editExpense || activeLinkedExpense?.expense} onClose={closeExpense}
        onSuccess={() => { closeExpense(); handleEditSuccess(); }} />
      <ConfirmationDialog
        open={Boolean(deleteTarget)}
        onClose={() => setDeleteTarget(null)}
        onConfirm={confirmDelete}
        title="Delete expense"
        message="Delete this expense? This action cannot be undone."
        confirmText="Delete"
        cancelText="Cancel"
        confirmColor="error"
      />
    </Box>
  );
}

ExpensesTab.propTypes = {
  requestedExpenseId: PropTypes.string,
  onCloseRequestedExpense: PropTypes.func,
  expenses: PropTypes.arrayOf(PropTypes.object).isRequired,
  loading: PropTypes.bool.isRequired,
  error: PropTypes.oneOfType([PropTypes.string, PropTypes.array, PropTypes.object]),
  onRetry: PropTypes.func.isRequired,
  propertyId: PropTypes.number,
  sharedPeriod: PropTypes.string.isRequired,
  unitId: PropTypes.oneOfType([PropTypes.number, PropTypes.string]),
  sharedFrom: PropTypes.string.isRequired,
  sharedTo: PropTypes.string.isRequired,
  onMutation: PropTypes.func.isRequired,
  registrationKey: PropTypes.string.isRequired,
  registerExport: PropTypes.func.isRequired
};
