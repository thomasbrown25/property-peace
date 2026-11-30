import { useEffect, useMemo, useState } from 'react';
import { Link } from 'react-router-dom';
import { PlusOutlined, SearchOutlined } from '@ant-design/icons';
import {
  alpha, Alert, Box, Button, Chip, CircularProgress, InputAdornment, MenuItem, Pagination, Stack, TextField, Typography, useTheme
} from '@mui/material';
import { listConditionReports, listTransitionChecklists } from 'api/leaseTransitionChecklists';
import conditionReportIcon from 'assets/images/app-icons/checklist-condition-report.webp';
import moveInIcon from 'assets/images/app-icons/checklist-move-in.webp';
import moveOutIcon from 'assets/images/app-icons/checklist-move-out.webp';
import ManagementPageHeader from 'components/headers/ManagementPageHeader';
import { creationActionSx } from 'components/headers/managementPageHeaderStyles';
import { useOrganization } from 'contexts/OrganizationContext';
import useFetchProperties from 'hooks/useFetchProperties';
import { filterControlSx, filterToolbarSearchSx, getFilterToolbarGridSx } from 'themes/filterControlStyles';
import { getManagementGridTableStyles } from 'themes/tableStyles';
import { formatDate2 } from 'utils/formatters';
import { buildChecklistPortfolioRows } from 'utils/leaseTransitionChecklists.mjs';
import { isSingleFamilyPropertyType } from 'utils/propertyType';
import { dashboardRaisedRowSx, dashboardRowLiftSx } from '../dashboard/dashboardEntrance.mjs';

const pageSize = 10;
const checklistIcons = { moveIn: moveInIcon, moveOut: moveOutIcon, report: conditionReportIcon };
const columns = ['Property · Unit', 'Checklist', 'Lease', 'Status', 'Updated'];
const gridTemplateColumns = 'minmax(130px, 1.25fr) minmax(180px, 1.6fr) minmax(70px, .65fr) minmax(100px, .85fr) minmax(75px, .65fr)';

export default function ChecklistPortfolio() {
  const theme = useTheme();
  const tableStyles = getManagementGridTableStyles(theme);
  const { currentOrganization, loading: organizationLoading } = useOrganization();
  const { properties } = useFetchProperties();
  const singleFamilyPropertyIds = useMemo(() => new Set(
    properties.filter((property) => isSingleFamilyPropertyType(property.propertyType ?? property.PropertyType))
      .map((property) => String(property.id ?? property.Id))
  ), [properties]);
  const organizationId = currentOrganization?.id;
  const [result, setResult] = useState(null);
  const [retry, setRetry] = useState(0);
  const [search, setSearch] = useState('');
  const [type, setType] = useState('all');
  const [page, setPage] = useState(0);

  useEffect(() => {
    if (organizationLoading) return;
    let active = true;

    Promise.allSettled([listTransitionChecklists(), listConditionReports()]).then(([handoffs, reports]) => {
      if (!active) return;
      const handoffsFailed = handoffs.status === 'rejected';
      const reportsFailed = reports.status === 'rejected';
      const error = handoffsFailed && reportsFailed ? 'Could not load checklists.'
        : handoffsFailed ? 'Could not load move-in and move-out handoff checklists.'
        : reportsFailed ? 'Could not load condition reports.' : '';
      setResult({ organizationId, rows: buildChecklistPortfolioRows(handoffs.value ?? [], reports.value ?? []), error });
    });

    return () => { active = false; };
  }, [organizationId, organizationLoading, retry]);

  const current = result && result.organizationId === organizationId ? result : null;
  const loading = organizationLoading || !current;
  const visibleRows = useMemo(() => {
    const query = search.trim().toLowerCase();
    return (current?.rows ?? []).filter(({ record, kind, title }) => (type === 'all' || kind === type) &&
      [title, record.title, record.propertyName || `Property ${record.propertyId}`, record.unitName, record.tenantName, record.leaseId && `Lease #${record.leaseId}`]
        .filter(Boolean).join(' ').toLowerCase().includes(query));
  }, [current, search, type]);
  const pageCount = Math.ceil(visibleRows.length / pageSize);
  const currentPage = Math.min(page, Math.max(0, pageCount - 1));

  return (
    <>
      <ManagementPageHeader
        title="Checklists"
        showBreadcrumbs={false}
        actions={
          <Button component={Link} to="/landlord/checklists?create=1" variant="contained" startIcon={<PlusOutlined />} sx={creationActionSx}>
            New checklist
          </Button>
        }
      />
      <Stack spacing={2}>
        <Box sx={getFilterToolbarGridSx([175])}>
          <TextField
            size="small"
            placeholder="Search checklists"
            value={search}
            onChange={(event) => { setSearch(event.target.value); setPage(0); }}
            slotProps={{
              htmlInput: { 'aria-label': 'Search checklists' },
              input: { sx: filterControlSx, startAdornment: <InputAdornment position="start"><SearchOutlined /></InputAdornment> }
            }}
            sx={filterToolbarSearchSx}
          />
          <TextField
            select
            size="small"
            value={type}
            onChange={(event) => { setType(event.target.value); setPage(0); }}
            slotProps={{ input: { sx: filterControlSx }, select: { SelectDisplayProps: { 'aria-label': 'Checklist type' } } }}
          >
            <MenuItem value="all">All types</MenuItem>
            <MenuItem value="moveIn">Move-in checklists</MenuItem>
            <MenuItem value="moveOut">Move-out checklists</MenuItem>
            <MenuItem value="report">Condition reports</MenuItem>
          </TextField>
        </Box>
        {loading ? <CircularProgress size={24} aria-label="Loading checklists" /> : (
          <>
            {current.error && (
              <Alert severity="error" action={<Button color="inherit" onClick={() => { setResult(null); setRetry((value) => value + 1); }}>Retry</Button>}>
                {current.error}
              </Alert>
            )}
            <Box sx={{ ...tableStyles.container, overflow: 'visible' }}>
              <Box role="table" aria-label="Checklists" sx={{ borderRadius: 'inherit' }}>
                <Box role="row" sx={{ ...tableStyles.header, gridTemplateColumns, borderTopLeftRadius: 'inherit', borderTopRightRadius: 'inherit' }}>
                  {columns.map((label) => (
                    <Typography key={label} role="columnheader" sx={tableStyles.heading}>{label}</Typography>
                  ))}
                </Box>
                {visibleRows.slice(currentPage * pageSize, (currentPage + 1) * pageSize).map(({ record, kind, path, comparePath, title, complete, progress }) => (
                  <Box
                    key={path}
                    role="row"
                    sx={{
                      ...tableStyles.row,
                      ...dashboardRaisedRowSx,
                      ...dashboardRowLiftSx,
                      borderRadius: '2px',
                      '@media (prefers-reduced-motion: no-preference)': {
                        ...dashboardRowLiftSx['@media (prefers-reduced-motion: no-preference)'],
                        // Keep the stretched link anchored to the full row as its text lifts.
                        '&:hover > [role="rowheader"]': { translate: 'none' },
                        '& > [role="rowheader"] a > span': { display: 'inline-block', transition: 'translate 160ms ease-out' },
                        '&:hover > [role="rowheader"] a > span': { translate: '0 -3px' }
                      },
                      display: 'grid',
                      gridTemplateColumns: { xs: 'repeat(2, minmax(0, 1fr))', md: gridTemplateColumns },
                      gap: { xs: 1, md: 2 },
                      alignItems: 'center',
                      py: 0.9,
                      overflowWrap: 'anywhere'
                    }}
                  >
                    <Stack role="cell" direction="row" alignItems="center" spacing={1.25} sx={{ gridColumn: { xs: '1 / -1', md: 'auto' } }}>
                      <Box
                        aria-hidden="true"
                        sx={{ display: 'grid', placeItems: 'center', width: 46, height: 46, borderRadius: 1.8, bgcolor: alpha(theme.palette.primary.main, 0.08), color: 'primary.main', flexShrink: 0 }}
                      >
                        <Box component="img" src={checklistIcons[kind] ?? conditionReportIcon} alt="" width={40} height={40} sx={{ display: 'block' }} />
                      </Box>
                      <Box sx={{ minWidth: 0 }}>
                        <Typography sx={{ fontSize: '0.8rem', fontWeight: 650 }}>{record.propertyName || `Property ${record.propertyId}`}</Typography>
                        {record.unitName && !singleFamilyPropertyIds.has(String(record.propertyId)) && (
                          <Typography sx={{ mt: 0.3, fontSize: '0.77rem', color: 'text.secondary' }}>{record.unitName}</Typography>
                        )}
                      </Box>
                    </Stack>
                    <Box role="rowheader" sx={{ minWidth: 0, gridColumn: { xs: '1 / -1', md: 'auto' } }}>
                      <Typography
                        component={Link}
                        to={path}
                        color="text.primary"
                        fontWeight={700}
                        sx={{
                          '&::after': { content: '""', position: 'absolute', inset: 0, zIndex: 1 },
                          '&:focus-visible::after': { outline: '2px solid', outlineColor: 'primary.main', outlineOffset: -2 }
                        }}
                      >
                        <Box component="span">{title}</Box>
                      </Typography>
                      {comparePath && (
                        <Typography component={Link} to={comparePath} color="text.secondary" display="block" sx={{ fontSize: '0.77rem', position: 'relative', zIndex: 2, width: 'fit-content' }}>
                          <Box component="span">Compare reports</Box>
                        </Typography>
                      )}
                    </Box>
                    <Typography role="cell" sx={{ fontSize: '0.8rem', fontWeight: 650 }}>{record.leaseId ? `Lease #${record.leaseId}` : '—'}</Typography>
                    <Box role="cell">
                      <Chip size="small" label={complete ? 'Complete' : 'In progress'} color="success" variant={complete ? 'filled' : 'combined'} />
                      {progress && <Typography display="block" sx={{ mt: 0.3, fontSize: '0.77rem', color: 'text.secondary' }}>{progress}</Typography>}
                    </Box>
                    <Box role="cell">
                      <Typography sx={{ display: { xs: 'block', md: 'none' }, fontSize: '0.7rem', color: 'text.secondary' }}>Updated</Typography>
                      <Typography sx={{ fontSize: '0.8rem', fontWeight: 650 }}>{formatDate2(record.updatedAt || record.createdAt || record.inspectionDate) || '—'}</Typography>
                    </Box>
                  </Box>
                ))}
              </Box>
              {!visibleRows.length && (
                <Typography variant="h6" fontWeight={700} sx={{ py: 7, px: 2, textAlign: 'center' }}>
                  {current.error ? 'No checklists to display.' : current.rows.length ? 'No checklists match your filters.' : 'No checklists yet.'}
                </Typography>
              )}
              {pageCount > 1 && (
                <Stack direction={{ xs: 'column', sm: 'row' }} spacing={1.5} alignItems="center" justifyContent="space-between" sx={{ p: 2 }}>
                  <Typography sx={{ fontSize: '0.76rem', color: 'text.secondary' }}>
                    Showing {currentPage * pageSize + 1}–{Math.min((currentPage + 1) * pageSize, visibleRows.length)} of {visibleRows.length}
                  </Typography>
                  <Pagination count={pageCount} page={currentPage + 1} onChange={(_, value) => setPage(value - 1)} color="primary" shape="rounded" />
                </Stack>
              )}
            </Box>
          </>
        )}
      </Stack>
    </>
  );
}
