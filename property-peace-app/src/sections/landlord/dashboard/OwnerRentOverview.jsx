import { useState } from 'react';
import { Box, Button, LinearProgress, Stack, Typography } from '@mui/material';
import { format } from 'date-fns';
import { Link as RouterLink } from 'react-router-dom';
import RecordPaymentModal from 'components/drawers/RecordPaymentModal';
import { useDrawer } from 'contexts/DrawerContext';
import { formatCurrency } from 'utils/formatters';
import { getOwnerRentOverview } from 'utils/ownerHome';

export default function OwnerRentOverview({ summary, loading, error, emptyPortfolio = false }) {
  const { notifyFinanceMutation } = useDrawer();
  const [paymentOpen, setPaymentOpen] = useState(false);
  if (emptyPortfolio) {
    return (
      <Box component="section" aria-labelledby="owner-rent-overview-heading" sx={{ pt: { xs: 3, md: 4 } }}>
        <Typography id="owner-rent-overview-heading" component="h2" variant="h5" fontWeight={700} sx={{ mb: 1.5 }}>
          Rent overview
        </Typography>
        <Typography color="text.secondary">Add a property to start tracking rent.</Typography>
      </Box>
    );
  }

  const rent = error ? null : getOwnerRentOverview(summary);
  const periodLabel = rent?.period ? format(new Date(`${rent.period}-01T12:00:00`), 'MMMM yyyy') : 'This month';

  return (
    <Box component="section" aria-labelledby="owner-rent-overview-heading" sx={{ pt: { xs: 3, md: 4 } }}>
      <Stack direction="row" alignItems="baseline" flexWrap="wrap" gap={1} sx={{ mb: 1.5 }}>
        <Typography id="owner-rent-overview-heading" component="h2" variant="h5" fontWeight={700}>
          Rent overview
        </Typography>
        {rent && (
          <Typography variant="body2" color="text.secondary">
            {periodLabel}
          </Typography>
        )}
      </Stack>
      <Stack
        spacing={1.25}
        sx={{ px: 2, py: 1.5, bgcolor: 'background.paper', border: '1px solid', borderColor: 'divider', borderRadius: 1.5 }}
      >
        {rent?.expectedRent > 0 && (
          <>
            <Stack direction="row" justifyContent="space-between" alignItems="baseline" flexWrap="wrap" gap={0.5}>
              <Typography variant="body2" color="text.secondary">
                <Box component="strong" sx={{ fontSize: '1.125rem', color: 'text.primary', fontVariantNumeric: 'tabular-nums' }}>
                  {formatCurrency(rent.income)}
                </Box>{' '}
                applied to scheduled rent of {formatCurrency(rent.expectedRent)}
              </Typography>
              <Typography variant="body2" color="text.secondary" aria-hidden="true">
                {Math.round(rent.collectionPct)}%
              </Typography>
            </Stack>
            <LinearProgress
              variant="determinate"
              color="success"
              value={rent.collectionPct}
              aria-label={`Rent collected for ${rent.period ? periodLabel : 'this month'}`}
              sx={{ height: 5, borderRadius: 8, bgcolor: 'action.selected', '& .MuiLinearProgress-bar': { borderRadius: 8 } }}
            />
            <Typography variant="caption" color="text.secondary">
              {rent.hasCurrentRentRoll && rent.currentRentRoll !== rent.expectedRent
                ? `Current rent roll: ${formatCurrency(rent.currentRentRoll)}/mo. This month's scheduled rent is ${formatCurrency(Math.abs(rent.scheduledRentDelta))} ${rent.scheduledRentDelta > 0 ? 'above' : 'below'} the current rent roll. It includes proration and leases starting later this month.`
                : 'Scheduled rent includes proration and leases starting later this month.'}
            </Typography>
            {rent.scheduledRentBreakdown.length > 0 && (
              <Box component="section" aria-label="Scheduled rent reconciliation" sx={{ pt: 0.5 }}>
                <Stack direction="row" justifyContent="space-between" flexWrap="wrap" columnGap={1} sx={{ mb: 0.5 }}>
                  <Typography variant="caption" color="text.secondary">Scheduled rent by lease</Typography>
                  <Typography variant="caption" color="text.secondary">Rent roll → Scheduled</Typography>
                </Stack>
                {rent.scheduledRentBreakdown.map((row) => (
                  <Stack key={row.leaseId} direction="row" justifyContent="space-between" spacing={1} sx={{ py: 0.25 }}>
                    <Typography variant="caption" color="text.secondary">
                      {row.propertyName}{row.unitName ? ` · ${row.unitName}` : ''}
                      {row.scheduledRent !== row.currentRentRoll && ` (${formatCurrency(row.scheduledRent - row.currentRentRoll)} change)`}
                    </Typography>
                    <Typography variant="caption" sx={{ fontVariantNumeric: 'tabular-nums' }}>
                      {formatCurrency(row.currentRentRoll)} → {formatCurrency(row.scheduledRent)}
                    </Typography>
                  </Stack>
                ))}
              </Box>
            )}
          </>
        )}
        {rent?.hasCashReceivedThisMonth && (
          <>
            <Typography variant="caption" color="text.secondary">
              Cash received this month: {formatCurrency(rent.cashReceivedThisMonth)}. Scheduled-rent progress uses {formatCurrency(rent.income)} applied to this month's charges.
            </Typography>
            <Box component="section" aria-label="Cash received and scheduled-rent bridge" sx={{ pt: 0.5 }}>
              <Typography variant="caption" color="text.secondary" display="block" sx={{ mb: 0.5 }}>
                Cash received → Applied to this month's scheduled rent → Not applied
              </Typography>
              <Stack direction="row" justifyContent="space-between" spacing={1} sx={{ py: 0.25 }}>
                <Typography variant="caption" color="text.secondary">{periodLabel} cash bridge</Typography>
                <Typography variant="caption" sx={{ fontVariantNumeric: 'tabular-nums' }}>
                  {formatCurrency(rent.cashReceivedThisMonth)} → {formatCurrency(rent.cashAppliedToScheduledRent)} → {formatCurrency(rent.cashNotAppliedToScheduledRent)}
                </Typography>
              </Stack>
              {rent.cashNotAppliedBreakdown.map((row) => (
                <Stack key={row.type} direction="row" justifyContent="space-between" spacing={1} sx={{ py: 0.25 }}>
                  <Typography variant="caption" color="text.secondary">{row.type} not applied to this month's scheduled rent</Typography>
                  <Typography variant="caption" sx={{ fontVariantNumeric: 'tabular-nums' }}>{formatCurrency(row.amount)}</Typography>
                </Stack>
              ))}
              {rent.priorCashAppliedToScheduledRent !== 0 && (
                <Typography variant="caption" color="text.secondary" display="block" sx={{ pt: 0.5 }}>
                  {formatCurrency(rent.priorCashAppliedToScheduledRent)} from receipts outside this month also applied to this month's scheduled rent.
                </Typography>
              )}
            </Box>
            {(rent.cashReceiptBreakdown.length > 0 || rent.scheduledRentAllocations.length > 0) && (
              <Box component="section" aria-label="Cash and scheduled rent reconciliation" sx={{ pt: 0.5 }}>
                <Stack direction="row" justifyContent="space-between" flexWrap="wrap" columnGap={1} sx={{ mb: 0.5 }}>
                  <Typography variant="caption" color="text.secondary">Posted cash receipts</Typography>
                  <Typography variant="caption" color="text.secondary">Received → Applied</Typography>
                </Stack>
                {rent.cashReceiptBreakdown.map((row) => (
                  <Stack key={row.paymentId} direction="row" justifyContent="space-between" spacing={1} sx={{ py: 0.25 }}>
                    <Typography variant="caption" color="text.secondary">
                      {row.propertyName} · {row.type} · {row.paymentDate ? format(new Date(row.paymentDate), 'MMM d') : 'Posted'}
                      {row.appliedToScheduledRent !== row.amount && ` (${formatCurrency(row.amount - row.appliedToScheduledRent)} not applied to this month's scheduled rent)`}
                    </Typography>
                    <Typography variant="caption" sx={{ fontVariantNumeric: 'tabular-nums' }}>
                      {formatCurrency(row.amount)} → {formatCurrency(row.appliedToScheduledRent)}
                    </Typography>
                  </Stack>
                ))}
                {rent.scheduledRentAllocations.length > 0 && (
                  <Typography variant="caption" color="text.secondary" display="block" sx={{ mt: 0.75, mb: 0.5 }}>
                    Payments and adjustments applied to this month's scheduled rent
                  </Typography>
                )}
                {rent.scheduledRentAllocations.map((row) => (
                  <Stack key={`allocation-${row.paymentId}`} direction="row" justifyContent="space-between" spacing={1} sx={{ py: 0.25 }}>
                    <Typography variant="caption" color="text.secondary">
                      {row.propertyName} · {row.paymentDate ? format(new Date(row.paymentDate), 'MMM d') : 'Posted'}
                    </Typography>
                    <Typography variant="caption" sx={{ fontVariantNumeric: 'tabular-nums' }}>
                      {formatCurrency(row.amount)}
                    </Typography>
                  </Stack>
                ))}
              </Box>
            )}
          </>
        )}
        <Stack direction="row" justifyContent="space-between" alignItems="center" flexWrap="wrap" columnGap={2}>
          <Stack direction="row" alignItems="center" flexWrap="wrap" columnGap={2}>
            <Typography variant="body2" color="text.secondary">
              {rent
                ? rent.expectedRent > 0
                  ? `${formatCurrency(rent.remainingRent)} remaining this month`
                  : 'No rent scheduled this month.'
                : !error && loading
                  ? 'Loading rent…'
                  : 'Rent data unavailable.'}
            </Typography>
            {rent?.overdue > 0 && (
              <Button
                component={RouterLink}
                to="/landlord/leases?view=overdue"
                size="small"
                color="error"
                sx={{
                  px: 0,
                  color: 'error.main',
                  textDecoration: 'underline',
                  textUnderlineOffset: '0.15em',
                  textTransform: 'none'
                }}
              >
                {formatCurrency(rent.overdue)} overdue
              </Button>
            )}
          </Stack>
          <Button onClick={() => setPaymentOpen(true)} size="small" sx={{ px: 0, textTransform: 'none' }}>
            Record payment
          </Button>
        </Stack>
      </Stack>
      <RecordPaymentModal open={paymentOpen} onClose={() => setPaymentOpen(false)} onSuccess={notifyFinanceMutation} />
    </Box>
  );
}
