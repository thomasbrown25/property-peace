
import { useState, useEffect, useMemo } from 'react';
import PropTypes from 'prop-types';
import useSWR from 'swr';

// material-ui
import {
  Box,
  Typography,
  TextField,
  Stack,
  InputAdornment,
  Paper,
  alpha,
  CircularProgress,
  FormControl,
  FormLabel,
  RadioGroup,
  FormControlLabel,
  Radio
} from '@mui/material';
import { LocalizationProvider, DatePicker } from '@mui/x-date-pickers';
import { AdapterDateFns } from '@mui/x-date-pickers/AdapterDateFns';
import CalendarMonthOutlinedIcon from '@mui/icons-material/CalendarMonthOutlined';
import DollarOutlined from '@ant-design/icons/DollarOutlined';
import { formatCurrency } from 'utils/formatters';
import { getFuturePaymentDateWarning } from 'utils/paymentDates';
import { normalizeRentBalance } from 'utils/rentBalance';
import { getCurrentRentPresentation } from 'utils/paymentSummaryPresentation';
import { useOrganization } from 'contexts/OrganizationContext';
import axiosServices from 'utils/axios';

// Parse currency string back to number
const parseCurrencyToNumber = (value) => {
  if (!value) return 0;
  // Remove currency symbols, commas, and spaces
  const cleaned = value.toString().replace(/[$,]/g, '').trim();
  const parsed = parseFloat(cleaned);
  return isNaN(parsed) ? 0 : parsed;
};

// ==============================|| PAYMENT ENTRY FORM ||============================== //

export default function PaymentEntryForm({ lease, paymentData, onPaymentDataChange, rentRecordOverride, cycleDueDate }) {

  const [deposits, setDeposits] = useState([]);
  const [loadingDeposits, setLoadingDeposits] = useState(true);

  const { currentOrganization } = useOrganization();
  const organizationId = currentOrganization?.id ?? currentOrganization?.Id;
  const leaseId = lease?.id ?? lease?.Id;
  const { data: rentRecords, isValidating: rentRecordsLoading } = useSWR(
    organizationId && leaseId ? ['payment-entry-rent', organizationId, leaseId] : null,
    async ([, requestOrganizationId, requestLeaseId]) => {
      const response = await axiosServices.get('/api/rent-collection', {
        params: { leaseId: requestLeaseId },
        headers: { 'X-Organization-Id': String(requestOrganizationId) }
      });
      return response.data?.data?.rentRecords || [];
    },
    { dedupingInterval: 0, revalidateOnFocus: false, shouldRetryOnError: false }
  );

  // Fetch deposits for this lease
  useEffect(() => {
    const fetchDeposits = async () => {
      if (!leaseId) {
        setDeposits([]);
        return;
      }

      setLoadingDeposits(true);
      try {
        const response = await axiosServices.get(`/api/deposit/lease/${leaseId}`);
        if (response.data && response.data.success) {
          setDeposits(response.data.data || []);
        }
      } catch (error) {
        console.error('Error fetching deposits:', error);
        setDeposits([]);
      } finally {
        setLoadingDeposits(false);
      }
    };

    fetchDeposits();
  }, [leaseId]);

  // Derive the selected record synchronously so defaults never use the previous lease's balance.
  const rentRecord = useMemo(() => {
    if (!leaseId) return null;
    const overrideLeaseId = rentRecordOverride?.leaseId ?? rentRecordOverride?.LeaseId;
    if (Number(overrideLeaseId) === Number(leaseId)) return rentRecordOverride;
    if (rentRecordsLoading) return null;
    return rentRecords?.find((record) => Number(record.leaseId ?? record.LeaseId) === Number(leaseId)) || null;
  }, [leaseId, rentRecords, rentRecordsLoading, rentRecordOverride]);


  const depositAmount = Number(lease?.depositAmount ?? lease?.DepositAmount ?? 0);
  const unpaidDeposit = useMemo(() => {
    const received = deposits
      .filter(d => (d.receivedDate ?? d.ReceivedDate) && !(d.refundedDate ?? d.RefundedDate))
      .reduce((sum, d) => sum + Number(d.amount ?? d.Amount ?? 0), 0);
    return Math.max(depositAmount - received, 0);
  }, [depositAmount, deposits]);

  const { rentDue, rentDueIsOverdue, currentMonthRentDue, overdueAmount } = normalizeRentBalance(rentRecord);
  const currentRentIsOverdue = rentRecord?.currentMonthRentIsOverdue ?? rentRecord?.CurrentMonthRentIsOverdue;
  const overdueRent = Math.min(rentDue, overdueAmount + (currentRentIsOverdue ? currentMonthRentDue : 0))
    || (rentDueIsOverdue ? rentDue : 0);
  const rentDuePresentation = getCurrentRentPresentation({
    dueDate: rentRecord?.currentMonthRentDueDate ?? rentRecord?.CurrentMonthRentDueDate,
    isOverdue: rentDueIsOverdue
  });
  const unpaidFees = useMemo(() => {
    const fees = rentRecord?.unpaidFees ?? rentRecord?.UnpaidFees ?? [];
    return fees.map((fee) => ({
      id: fee.feeId ?? fee.FeeId ?? fee.id ?? fee.Id,
      name: fee.name ?? fee.Name ?? 'Fee',
      amount: Number(fee.amountDue ?? fee.AmountDue ?? fee.amount ?? fee.Amount ?? 0),
      dueDate: fee.dueDate ?? fee.DueDate
    }));
  }, [rentRecord]);
  const nextMonthRent = rentRecord?.nextMonthRent ?? rentRecord?.NextMonthRent;
  const advanceDueDate = nextMonthRent?.dueDate ?? nextMonthRent?.DueDate;
  const advanceAmount = Number(nextMonthRent?.amount ?? nextMonthRent?.Amount ?? 0);
  const earlierRentDue = Number(nextMonthRent?.earlierRentDue ?? nextMonthRent?.EarlierRentDue ?? 0);
  const hasUnpaidDeposit = unpaidDeposit > 0;
  const summaryLoading = (!rentRecord && rentRecordsLoading) || loadingDeposits;
  const advanceMonth = advanceDueDate && new Date(`${advanceDueDate.slice(0, 10)}T12:00:00`)
    .toLocaleDateString('en-US', { month: 'long', year: 'numeric' });
  const allocations = [
    { id: 'rent', label: 'Rent', amount: rentDue },
    ...(depositAmount > 0 ? [{ id: 'deposit', label: 'Security deposit', amount: unpaidDeposit }] : []),
    ...unpaidFees.filter((fee) => fee.id && fee.amount > 0).map((fee) => ({ ...fee, id: `fee-${fee.id}`, label: fee.name })),
    ...(advanceMonth && advanceAmount > 0 ? [{
      id: 'advance',
      label: `${advanceMonth} rent (advance)`,
      amount: Math.round((advanceAmount + earlierRentDue) * 100) / 100
    }] : [])
  ];
  const defaultAllocation = cycleDueDate
    ? (advanceAmount > 0 && cycleDueDate.slice(0, 7) === advanceDueDate?.slice(0, 7) ? 'advance' : 'rent')
    : (allocations.find(({ id, amount }) => id !== 'advance' && amount > 0)?.id || 'rent');
  const allocationId = paymentData.paymentAllocation || defaultAllocation;
  const allocation = allocations.find(({ id }) => id === allocationId);
  const allocationAvailable = Boolean(allocation);
  const allocationAmount = allocation?.amount ?? 0;
  let amountError = '';
  if (!summaryLoading && !allocationAvailable) {
    amountError = 'This balance is no longer available. Choose where to apply the payment.';
  } else if (paymentData.amount > 0 && (allocationId === 'advance' || allocationId.startsWith('fee-'))) {
    if (paymentData.amount > allocationAmount) {
      amountError = `Enter ${formatCurrency(allocationAmount)} or less for this payment.`;
    } else if (allocationId === 'advance' && paymentData.amount <= earlierRentDue) {
      amountError = `Enter more than ${formatCurrency(earlierRentDue)} to apply a payment to ${advanceMonth} rent.`;
    }
  }

  useEffect(() => {
    if (summaryLoading) return;
    const keepAmount = !allocationAvailable || paymentData.suppressAutoPrefill || paymentData.amountEdited;
    const amount = keepAmount ? paymentData.amount : allocationAmount;
    const amountDisplay = keepAmount ? paymentData.amountDisplay : (amount > 0 ? formatCurrency(amount) : '');
    const error = keepAmount ? amountError : '';
    if (paymentData.paymentAllocation === allocationId && (paymentData.amountError || '') === error
      && paymentData.amount === amount && paymentData.amountDisplay === amountDisplay) return;
    onPaymentDataChange({ ...paymentData, paymentAllocation: allocationId, amount, amountDisplay, amountError: error });
  }, [summaryLoading, allocationId, allocationAmount, allocationAvailable, amountError, paymentData, onPaymentDataChange]);

  const handleAllocationChange = (event) => {
    const selected = allocations.find(({ id }) => id === event.target.value);
    if (!selected) return;

    onPaymentDataChange({
      ...paymentData,
      paymentAllocation: selected.id,
      amount: selected.amount,
      amountDisplay: selected.amount > 0 ? formatCurrency(selected.amount) : '',
      amountEdited: false,
      suppressAutoPrefill: false,
      amountError: ''
    });
  };

  const handleAmountChange = (value) => {
    const parsed = parseCurrencyToNumber(value);
    onPaymentDataChange({
      ...paymentData,
      amount: parsed,
      amountDisplay: value,
      amountEdited: true
    });
  };

  const handleAmountBlur = (value) => {
    const parsed = parseCurrencyToNumber(value);
    if (parsed > 0) {
      onPaymentDataChange({
        ...paymentData,
        amount: parsed,
        amountDisplay: formatCurrency(parsed)
      });
    } else {
      onPaymentDataChange({
        ...paymentData,
        amount: 0,
        amountDisplay: ''
      });
    }
  };

  return (
    <Box>
      <Typography variant="h6" sx={{ mb: 2 }}>
        Payment details
      </Typography>

      {/* Payment Summary */}
      <Paper
        variant="outlined"
        sx={{
          p: 2.5,
          mb: 3,
          borderRadius: 1.5,
          bgcolor: 'background.paper',
          borderColor: 'divider',
          boxShadow: 'none'
        }}
      >
        <Typography variant="subtitle2" sx={{ mb: 2, fontWeight: 600 }}>
          Payment summary
        </Typography>
        {summaryLoading ? (
          <Box sx={{ display: 'flex', justifyContent: 'center', py: 2 }}>
            <CircularProgress size={24} />
          </Box>
        ) : (
          <Stack spacing={2}>
            <Stack direction="row" justifyContent="space-between" alignItems="flex-start" spacing={2}>
              <Box sx={{ minWidth: 0 }}>
                <Typography variant="body2" fontWeight={500}>Rent due</Typography>
                {rentDue > 0 && rentDuePresentation.dueLabel && (
                  <Typography variant="caption" color="text.secondary" sx={{ display: 'block', mt: 0.25 }}>
                    {rentDuePresentation.dueLabel}
                  </Typography>
                )}
              </Box>
              <Typography variant="body2" fontWeight={600} sx={{ flexShrink: 0, fontVariantNumeric: 'tabular-nums' }}>
                {formatCurrency(rentDue)}
              </Typography>
            </Stack>
            {hasUnpaidDeposit && (
              <Stack direction="row" justifyContent="space-between" alignItems="flex-start" spacing={2}>
                <Typography variant="body2" fontWeight={500}>Security deposit due</Typography>
                <Typography variant="body2" fontWeight={600} sx={{ flexShrink: 0, fontVariantNumeric: 'tabular-nums' }}>
                  {formatCurrency(unpaidDeposit)}
                </Typography>
              </Stack>
            )}
            {unpaidFees.map((fee) => (
              <Stack key={fee.id ?? `${fee.name}-${fee.dueDate ?? ''}`} direction="row" justifyContent="space-between" alignItems="flex-start" spacing={2}>
                <Typography variant="body2" fontWeight={500}>{fee.name}</Typography>
                <Typography variant="body2" fontWeight={600} sx={{ flexShrink: 0, fontVariantNumeric: 'tabular-nums' }}>
                  {formatCurrency(fee.amount)}
                </Typography>
              </Stack>
            ))}
            {rentDueIsOverdue && overdueRent > 0 && (
              <Stack direction="row" justifyContent="space-between" alignItems="center" spacing={2}
                sx={{ p: 1.25, borderRadius: 1, bgcolor: (theme) => alpha(theme.palette.error.main, 0.06) }}>
                <Typography variant="body2" color="error.main">Overdue rent (included above)</Typography>
                <Typography variant="body2" fontWeight={600} color="error.main" sx={{ flexShrink: 0, fontVariantNumeric: 'tabular-nums' }}>
                  {formatCurrency(overdueRent)}
                </Typography>
              </Stack>
            )}
          </Stack>
        )}
      </Paper>

      {!summaryLoading && (allocations.length > 1 || !allocationAvailable) && (
        <FormControl component="fieldset" sx={{ mb: 2 }}>
          <FormLabel component="legend">Apply payment to</FormLabel>
          <RadioGroup value={allocationAvailable ? allocationId : ''} onChange={handleAllocationChange}>
            {allocations.map(({ id, label }) => (
              <FormControlLabel key={id} value={id} control={<Radio />} label={label} />
            ))}
          </RadioGroup>
        </FormControl>
      )}

      {/* Payment Date */}
      <LocalizationProvider dateAdapter={AdapterDateFns}>
        <DatePicker
          label="Payment Date"
          value={paymentData.paymentDate}
          onChange={(newDate) => {
            onPaymentDataChange({
              ...paymentData,
              paymentDate: newDate || new Date()
            });
          }}
          slotProps={{
            textField: {
              fullWidth: true,
              size: 'medium',
              helperText: getFuturePaymentDateWarning(paymentData.paymentDate),
              sx: {
                mb: 3,
                '& .MuiOutlinedInput-root': {
                  borderRadius: 1.5
                }
              },
              InputProps: {
                startAdornment: (
                  <InputAdornment position="start">
                    <CalendarMonthOutlinedIcon sx={{ color: 'text.secondary' }} />
                  </InputAdornment>
                )
              }
            }
          }}
        />
      </LocalizationProvider>

      {/* Payment Amount */}
      <TextField
        label="Payment Amount"
        value={paymentData.amountDisplay}
        onChange={(e) => handleAmountChange(e.target.value)}
        onBlur={(e) => handleAmountBlur(e.target.value)}
        fullWidth
        size="medium"
        InputProps={{
          startAdornment: (
            <InputAdornment position="start">
              <DollarOutlined style={{ fontSize: 20, color: '#41a541' }} />
            </InputAdornment>
          )
        }}
        error={Boolean(amountError)}
        helperText={amountError || (!summaryLoading && allocationId === 'advance' && earlierRentDue > 0
          ? `Includes ${formatCurrency(earlierRentDue)} in earlier rent.`
          : undefined)}
        sx={{
          mb: 3,
          '& .MuiOutlinedInput-root': {
            borderRadius: 1.5
          }
        }}
        placeholder="Enter amount"
      />

    </Box>
  );
}

PaymentEntryForm.propTypes = {
  lease: PropTypes.object.isRequired,
  paymentData: PropTypes.object.isRequired,
  onPaymentDataChange: PropTypes.func.isRequired,
  rentRecordOverride: PropTypes.object,
  cycleDueDate: PropTypes.string
};
