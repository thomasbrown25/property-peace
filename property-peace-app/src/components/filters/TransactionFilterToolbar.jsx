import { useId, useState } from 'react';
import PropTypes from 'prop-types';
import {
  alpha,
  Badge,
  Box,
  Button,
  Chip,
  Drawer,
  FormControl,
  FormLabel,
  InputAdornment,
  MenuItem,
  OutlinedInput,
  Popover,
  Select,
  Stack,
  Typography,
  useMediaQuery,
  useTheme
} from '@mui/material';

import AppIcon from 'components/AppIcon';
import { filterControlSx, filterToolbarSearchSx, getFilterToolbarGridSx } from 'themes/filterControlStyles';
import { getActiveFilterCount, hasActiveToolbarFilters, resolveTransactionSearchLabel } from './transactionFilterToolbarUtils';

function SelectControl({ value, onChange, options, ariaLabel }) {
  const labelId = useId();
  return (
    <FormControl size="small" sx={{ gap: 0.75 }}>
      <FormLabel id={labelId}>{ariaLabel}</FormLabel>
      <Select size="small" value={value} onChange={(event) => onChange(event.target.value)} labelId={labelId} sx={filterControlSx}>
        {options.map((option) => <MenuItem key={option.value} value={option.value}>{option.label}</MenuItem>)}
      </Select>
    </FormControl>
  );
}

SelectControl.propTypes = {
  value: PropTypes.any,
  onChange: PropTypes.func.isRequired,
  options: PropTypes.arrayOf(PropTypes.shape({ value: PropTypes.any.isRequired, label: PropTypes.string.isRequired })).isRequired,
  ariaLabel: PropTypes.string.isRequired
};

function AdvancedFilterFields({ filters }) {
  return (
    <Stack spacing={1.5}>
      {filters.map((filter) => (
        <SelectControl key={filter.key} value={filter.value} onChange={filter.onChange} options={filter.options} ariaLabel={filter.label} />
      ))}
    </Stack>
  );
}

AdvancedFilterFields.propTypes = { filters: PropTypes.array.isRequired };

export default function TransactionFilterToolbar({
  search,
  onSearchChange,
  searchPlaceholder,
  searchLabel,
  propertyControl,
  propertyLabel = 'Property scope',
  period,
  onPeriodChange,
  periodOptions,
  sort,
  onSortChange,
  sortOptions,
  filters = [],
  activeChips = [],
  onClearAll,
  customDates,
  onCustomDatesChange,
  resultSummary
}) {
  const theme = useTheme();
  const searchId = useId();
  const isMobile = useMediaQuery(theme.breakpoints.down('md'));
  const [filterAnchor, setFilterAnchor] = useState(null);
  const [mobileFiltersOpen, setMobileFiltersOpen] = useState(false);
  const activeFilterCount = getActiveFilterCount(filters);
  const hasActiveFilters = hasActiveToolbarFilters(search, activeChips);
  const filterButtonLabel = activeFilterCount ? `Filters ${activeFilterCount}` : 'Filters';
  const hasSort = Boolean(sortOptions?.length);

  const openFilters = (event) => {
    if (isMobile) setMobileFiltersOpen(true);
    else setFilterAnchor(event.currentTarget);
  };

  return (
    <Box>
      <Box sx={{ ...getFilterToolbarGridSx(hasSort ? [155, 125, 104, 138] : [155, 125, 104]), alignItems: 'end' }}>
        <Stack spacing={0.75} sx={filterToolbarSearchSx}>
          <FormLabel htmlFor={searchId}>Search</FormLabel>
          <OutlinedInput
            id={searchId}
            value={search}
            onChange={(event) => onSearchChange(event.target.value)}
            placeholder={searchPlaceholder}
            type="search"
            inputProps={{ 'aria-label': resolveTransactionSearchLabel(searchLabel) }}
            size="small"
            startAdornment={<InputAdornment position="start"><AppIcon name="magnifier" /></InputAdornment>}
            sx={{ ...filterControlSx, ...filterToolbarSearchSx }}
          />
        </Stack>

        <Stack spacing={0.75} sx={{ maxWidth: { md: 240 }, '& .MuiOutlinedInput-root': filterControlSx }}>
          {propertyLabel && <Typography variant="body2" color="text.secondary">{propertyLabel}</Typography>}
          {propertyControl}
        </Stack>
        <SelectControl value={period} onChange={onPeriodChange} options={periodOptions} ariaLabel="Date" />

        <Button
          size="small"
          variant="outlined"
          onClick={openFilters}
          startIcon={<Badge color="primary" variant="dot" invisible={!activeFilterCount}><AppIcon name="filter" /></Badge>}
          aria-haspopup="true"
          aria-expanded={isMobile ? mobileFiltersOpen : Boolean(filterAnchor)}
          sx={{ ...filterControlSx, minHeight: 32, textTransform: 'none', fontWeight: 700, whiteSpace: 'nowrap' }}
        >
          {filterButtonLabel}
        </Button>

        {hasSort && <SelectControl value={sort} onChange={onSortChange} options={sortOptions} ariaLabel="Sort" />}
      </Box>

      {period === 'custom' && customDates && (
        <Stack direction="row" spacing={1} sx={{ mt: 1.25, maxWidth: 390 }}>
          <Stack spacing={0.75} flex={1} minWidth={0}>
            <FormLabel htmlFor={`${searchId}-start`}>Start date</FormLabel>
            <OutlinedInput id={`${searchId}-start`} type="date" size="small" fullWidth value={customDates.startDate} onChange={(event) => onCustomDatesChange({ ...customDates, startDate: event.target.value })} sx={filterControlSx} />
          </Stack>
          <Stack spacing={0.75} flex={1} minWidth={0}>
            <FormLabel htmlFor={`${searchId}-end`}>End date</FormLabel>
            <OutlinedInput id={`${searchId}-end`} type="date" size="small" fullWidth value={customDates.endDate} onChange={(event) => onCustomDatesChange({ ...customDates, endDate: event.target.value })} sx={filterControlSx} />
          </Stack>
        </Stack>
      )}

      {(hasActiveFilters || resultSummary) && (
        <Stack direction="row" alignItems="center" justifyContent="space-between" spacing={1} sx={{ mt: 1.25 }}>
          <Stack direction="row" spacing={0.7} useFlexGap flexWrap="wrap" alignItems="center" minWidth={0}>
            {activeChips.map((chip) => <Chip key={chip.key} label={chip.label} onDelete={chip.onDelete} size="small" variant="outlined" sx={{ height: 26, bgcolor: alpha(theme.palette.primary.main, theme.palette.mode === 'dark' ? 0.09 : 0.035) }} />)}
            {resultSummary && <Typography variant="body2" color="text.secondary">{resultSummary}</Typography>}
          </Stack>
          {hasActiveFilters && <Button size="small" onClick={onClearAll} sx={{ flexShrink: 0, px: 0.5, textTransform: 'none' }}>Clear all</Button>}
        </Stack>
      )}

      <Popover
        open={Boolean(filterAnchor)}
        anchorEl={filterAnchor}
        onClose={() => setFilterAnchor(null)}
        anchorOrigin={{ vertical: 'bottom', horizontal: 'right' }}
        transformOrigin={{ vertical: 'top', horizontal: 'right' }}
        slotProps={{ paper: { sx: { mt: 0.75, width: 300, p: 2, borderRadius: 2.25, boxShadow: `0 18px 46px ${alpha('#061e35', 0.18)}` } } }}
      >
        <Stack direction="row" justifyContent="space-between" alignItems="center" sx={{ mb: 1.5 }}>
          <Box><Typography fontWeight={750}>More filters</Typography><Typography sx={{ mt: 0.2, fontSize: '0.72rem', color: 'text.secondary' }}>Refine this financial view</Typography></Box>
          {hasActiveFilters && <Button size="small" onClick={onClearAll} sx={{ textTransform: 'none' }}>Clear all</Button>}
        </Stack>
        <AdvancedFilterFields filters={filters} />
      </Popover>

      <Drawer anchor="bottom" open={mobileFiltersOpen} onClose={() => setMobileFiltersOpen(false)} PaperProps={{ sx: { maxHeight: '82vh', borderRadius: '18px 18px 0 0' } }}>
        <Box sx={{ p: 2, overflowY: 'auto' }}>
          <Box sx={{ width: 42, height: 4, borderRadius: 4, bgcolor: 'divider', mx: 'auto', mb: 1.75 }} />
          <Stack direction="row" justifyContent="space-between" alignItems="center" sx={{ mb: 2 }}>
            <Box><Typography variant="h6" fontWeight={750}>Filters</Typography><Typography sx={{ mt: 0.2, fontSize: '0.75rem', color: 'text.secondary' }}>Narrow this financial view</Typography></Box>
            <Button color="inherit" onClick={() => setMobileFiltersOpen(false)} aria-label="Close filters" sx={{ minWidth: 40, width: 40, height: 40, borderRadius: '50%' }}><AppIcon name="close" /></Button>
          </Stack>
          <AdvancedFilterFields filters={filters} />
          <Stack direction="row" spacing={1} sx={{ mt: 2.5 }}>
            <Button variant="outlined" fullWidth onClick={onClearAll} sx={{ textTransform: 'none' }}>Clear all</Button>
            <Button variant="contained" fullWidth onClick={() => setMobileFiltersOpen(false)} sx={{ textTransform: 'none', fontWeight: 700 }}>Apply filters</Button>
          </Stack>
        </Box>
      </Drawer>
    </Box>
  );
}

TransactionFilterToolbar.propTypes = {
  search: PropTypes.string.isRequired,
  onSearchChange: PropTypes.func.isRequired,
  searchPlaceholder: PropTypes.string.isRequired,
  searchLabel: PropTypes.string,
  propertyControl: PropTypes.node.isRequired,
  propertyLabel: PropTypes.string,
  period: PropTypes.string.isRequired,
  onPeriodChange: PropTypes.func.isRequired,
  periodOptions: PropTypes.array.isRequired,
  sort: PropTypes.string,
  onSortChange: PropTypes.func,
  sortOptions: PropTypes.array,
  filters: PropTypes.array,
  activeChips: PropTypes.array,
  onClearAll: PropTypes.func.isRequired,
  customDates: PropTypes.shape({ startDate: PropTypes.string, endDate: PropTypes.string }),
  onCustomDatesChange: PropTypes.func,
  resultSummary: PropTypes.string
};
