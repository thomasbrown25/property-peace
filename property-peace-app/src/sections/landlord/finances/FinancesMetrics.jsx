import { alpha, Box, Grid, Stack, Typography, useTheme } from '@mui/material';

import BrandedIcon from 'components/BrandedIcon';
import { cardDealAnimationSx } from 'utils/cardDealAnimation';

const money = new Intl.NumberFormat('en-US', { style: 'currency', currency: 'USD' });

function MetricCard({ label, value, available, note, artwork, onSelect }) {
  const theme = useTheme();
  const displayValue = available ? money.format(value) : 'Unavailable';

  return (
    <Box
      component="button"
      type="button"
      onClick={available ? onSelect : undefined}
      disabled={!available}
      aria-label={`${label}: ${displayValue}. ${note}`}
      sx={{
        width: '100%',
        minHeight: 112,
        p: 2,
        borderRadius: 2.5,
        border: `1px solid ${alpha(theme.palette.divider, 0.18)}`,
        bgcolor: 'background.paper',
        color: 'text.primary',
        textAlign: 'left',
        font: 'inherit',
        cursor: available ? 'pointer' : 'default',
        opacity: available ? 1 : 0.78,
        boxShadow: `0 7px 24px ${alpha(theme.palette.primary.dark, 0.055)}`,
        transition: 'transform 150ms ease, border-color 150ms ease',
        '&:hover': available ? { transform: 'translateY(-2px)', borderColor: alpha(theme.palette.primary.main, 0.45) } : {},
        '&:focus-visible': { outline: `3px solid ${alpha(theme.palette.primary.main, 0.28)}`, outlineOffset: 2 }
      }}
    >
      <Stack direction="row" justifyContent="space-between" alignItems="flex-start" spacing={1.5}>
        <Box minWidth={0}>
          <Typography variant="overline" color="text.secondary" fontWeight={700}>{label}</Typography>
          <Typography variant="h3" sx={{ mt: 0.45, fontWeight: 800 }} noWrap>{displayValue}</Typography>
          <Typography variant="caption" color="text.secondary">{note}</Typography>
        </Box>
        <BrandedIcon name={artwork} size={44} />
      </Stack>
    </Box>
  );
}

export default function FinancesMetrics({ overview, collectedThisMonth, collectedThisMonthAvailable, onSelectMetric }) {
  const metrics = [
    {
      key: 'income',
      label: 'Income',
      value: overview?.cameIn,
      available: Boolean(overview?.fieldAvailability?.cameIn),
      note: 'Recorded money that came in',
      artwork: 'leaseRentRoll'
    },
    {
      key: 'expenses',
      label: 'Expenses',
      value: overview?.wentOut,
      available: Boolean(overview?.fieldAvailability?.wentOut),
      note: 'Recorded money that went out',
      artwork: 'uploadDocument'
    },
    {
      key: 'net-cash-flow',
      label: 'Net cash flow',
      value: overview?.recordedNetCashFlow,
      available: Boolean(overview?.fieldAvailability?.recordedNetCashFlow),
      note: 'Recorded income minus expenses',
      artwork: 'leaseOutstanding'
    },
    {
      key: 'collected-this-month',
      label: 'Collected this month',
      value: collectedThisMonth,
      available: collectedThisMonthAvailable,
      note: 'Completed payments in the current month',
      artwork: 'payment'
    }
  ];

  return (
    <Grid container spacing={1.5} sx={{ ...cardDealAnimationSx, mb: 2.5 }}>
      {metrics.map((metric, index) => (
        <Grid key={metric.key} size={{ xs: 12, sm: 6, xl: 3 }} style={{ '--deal-delay': `${index * 55}ms` }}>
          <MetricCard {...metric} onSelect={() => onSelectMetric(metric.key)} />
        </Grid>
      ))}
    </Grid>
  );
}
