import { useEffect, useMemo, useRef, useState } from 'react';
import { Alert, Autocomplete, Box, Button, ButtonBase, Checkbox, CircularProgress, Dialog, DialogActions, DialogContent, DialogTitle, Divider, FormControlLabel, LinearProgress, MenuItem, Stack, Tab, Tabs, TextField, Typography } from '@mui/material';
import { format, parseISO } from 'date-fns';
import { Link, useLocation, useNavigate, useParams, useSearchParams } from 'react-router-dom';
import MainCard from 'components/MainCard';
import AppIcon from 'components/AppIcon';
import PageBreadcrumbs from 'components/breadcrumbs/PageBreadcrumbs';
import { useOrganization } from 'contexts/OrganizationContext';
import { WREN_HANDOFF_CHECKLIST_CHANGED_EVENT } from 'contexts/WrenConversationContext';
import useFetchProperties from 'hooks/useFetchProperties';
import ChecklistPortfolio from 'sections/landlord/checklists/ChecklistPortfolio';
import MoveInHandoffDrawer from 'sections/landlord/checklists/MoveInHandoffDrawer';
import { MoveInChecklistHeader, MoveInReportTaskRow, MoveInTaskRow, MoveInTaskSquare } from 'sections/landlord/checklists/MoveInChecklistLayout';
import LeaseChecklistLinkPrompt from 'sections/lease-builder/LeaseChecklistLinkPrompt';
import axiosServices from 'utils/axios';
import { getLeaseOptions, leaseDates } from 'utils/checklistLeaseOptions.mjs';
import { formatZonedDateTime } from 'utils/leads';
import { buildChecklistComparisonPaths, buildReportPath, clearChecklistIntent, formatHandoffProgress, getChecklistIntent, getConditionReportPercent, getHandoffItems, handoffTitle, MOVE_IN_INTENT } from 'utils/leaseTransitionChecklists.mjs';
import {
  detachConditionReport, emailHandoffSchedule, getTransitionChecklist, linkConditionReport, listConditionReports,
  listLinkableTransitionChecklists, listTransitionChecklists, saveHandoffSchedule, saveTransitionItem, startConditionReport, startTransitionChecklist
} from 'api/leaseTransitionChecklists';

const checklistsPath = '/landlord/checklists';
const multiUnitTypes = ['multiunit', 'smallmultifamily', 'apartmentbuilding', 'multifamily', 'other'];
const propertyLabel = (property) => property.name || property.streetAddress || `Property ${property.id}`;
const errorText = (error) => error?.response?.data?.message || error.message || 'Something went wrong. Try again.';

const moveInTasks = {
  'unit-ready': { label: 'Confirm unit is ready', description: 'Verify cleaning, essential repairs, locks, and safety devices.' },
  'access-devices': { label: 'Hand over keys and access', description: 'Confirm the tenant received the keys, fobs, remotes, or passes they need.' },
  'share-records': { label: 'Share move-in info', description: 'Share rent payment instructions, maintenance and emergency contacts, and any utility or building instructions.' }
};

const emailStatusLabels = {
  notSent: 'Pickup email not sent',
  sending: 'Pickup email sending',
  sent: 'Pickup email sent',
  failed: 'Pickup email could not be sent',
  needsReview: 'Pickup email delivery could not be confirmed'
};

export default function LeaseTransitionChecklistsPage() {
  const [params] = useSearchParams();
  const { transitionId } = useParams();
  const navigate = useNavigate();
  const { state: reportDraft } = useLocation();
  if (transitionId) return <HandoffDetail key={transitionId} id={transitionId} />;

  const hasRentalContext = ['propertyId', 'unitId', 'leaseId', 'phase'].some((key) => params.has(key));
  const create = params.has('create') || hasRentalContext || params.get('view') === 'reports' || getChecklistIntent(params);
  return create ? (
    <ChecklistHome key={params.toString()} params={params} navigate={navigate} reportDraft={reportDraft} />
  ) : <ChecklistPortfolio />;
}

export function ChecklistHome({ params, navigate, reportDraft, fixedProperty = null, embedded = false }) {
  const { properties, isLoading, propertiesError, propertiesRefetch } = useFetchProperties();
  const [propertyId, setPropertyId] = useState(fixedProperty ? String(fixedProperty.id) : params.get('propertyId') || '');
  const [unitId, setUnitId] = useState(params.get('unitId') || '');
  const [leaseId, setLeaseId] = useState(params.get('leaseId') || '');
  const [section, setSection] = useState(params.get('view') === 'reports' ? 'reports' : 'handoff');
  const [home, setHome] = useState(null);
  const [history, setHistory] = useState(null);
  const [inspectionDate, setInspectionDate] = useState(reportDraft?.inspectionDate || '');
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState('');
  const [retry, setRetry] = useState(0);
  const [pendingLink, setPendingLink] = useState(null);
  const requests = useRef({});
  const property = fixedProperty || (properties || []).find((option) => String(option.id) === propertyId) || null;
  const requiresUnit = multiUnitTypes.includes(String(property?.propertyType || '').toLowerCase());
  const propertyScope = property?.id;
  const homeReady = home !== null && home.propertyId === propertyScope;
  const fixedPropertyUnits = useMemo(() => fixedProperty?.units || fixedProperty?.Units || [], [fixedProperty]);
  const units = homeReady ? (requiresUnit ? home.units : fixedPropertyUnits) : [];
  const homeLeases = homeReady ? home.leases ?? [] : [];
  const leaseLookupFailed = homeReady && home.leases === null;
  const leaseOptions = getLeaseOptions(homeLeases, unitId || null);
  const scopedLease = homeLeases.find((lease) => String(lease.id) === leaseId && (!unitId || String(lease.unitId) === unitId));
  if (scopedLease && !leaseOptions.some(({ lease }) => lease.id === scopedLease.id)) leaseOptions.push({ lease: scopedLease });
  const ready = Boolean(propertyScope && homeReady && !(leaseId && leaseLookupFailed) &&
    (!requiresUnit || units.some((unit) => String(unit.id) === unitId)));
  const selectedLease = leaseOptions.find(({ lease }) => String(lease.id) === leaseId)?.lease;
  const activeLeaseId = selectedLease?.id;
  const historyUnitId = fixedProperty && !requiresUnit ? undefined : unitId || undefined;
  const scopeKey = `${propertyScope}/${historyUnitId || ''}/${activeLeaseId}/${section}`;
  const records = history?.key === scopeKey ? history.records : null;
  const requestedPhase = params.get('phase');
  const focusPhase = ['moveIn', 'moveOut'].includes(requestedPhase) ? requestedPhase : (getChecklistIntent(`?${params}`) ? 'moveIn' : '');
  const propertyOrigin = embedded ? { fromPropertyChecklists: true } : undefined;
  const comparePaths = buildChecklistComparisonPaths(records || [], section, unitId);

  useEffect(() => {
    if (!fixedProperty || requiresUnit || unitId || fixedPropertyUnits.length !== 1) return;
    setUnitId(String(fixedPropertyUnits[0].id ?? fixedPropertyUnits[0].Id));
  }, [fixedProperty, requiresUnit, unitId, fixedPropertyUnits]);

  useEffect(() => {
    if (!propertyScope) return;
    let active = true;
    const calls = [axiosServices.get(`/api/Lease/property/${propertyScope}/checklist-options`)];
    if (requiresUnit) calls.push(axiosServices.get(`/api/unit/${propertyScope}`));
    Promise.allSettled(calls).then(([leases, unitsResponse]) => {
      if (!active) return;
      if (unitsResponse && (unitsResponse.status === 'rejected' || !unitsResponse.value.data?.success)) throw new Error('Could not load the rental units.');
      const leaseResponse = leases.status === 'fulfilled' ? leases.value.data : null;
      setHome({ propertyId: propertyScope, leases: leaseResponse?.success ? leaseResponse.data || [] : null, units: unitsResponse?.value.data.data || fixedPropertyUnits });
    }).catch((cause) => { if (active) setError(errorText(cause)); });
    return () => { active = false; };
  }, [propertyScope, requiresUnit, retry, fixedPropertyUnits]);

  useEffect(() => {
    if (!ready) return;
    let active = true;
    const load = section === 'reports' ? listConditionReports : listTransitionChecklists;
    load({ propertyId: propertyScope, unitId: historyUnitId, leaseId: activeLeaseId })
      .then((items) => { if (active) setHistory({ key: scopeKey, records: items }); })
      .catch((cause) => { if (active) setError(errorText(cause)); });
    return () => { active = false; };
  }, [ready, section, propertyScope, historyUnitId, activeLeaseId, scopeKey, retry]);

  const openChecklist = (record) => navigate(`${checklistsPath}/handoff/${record.id}`, { state: propertyOrigin });
  const start = async (phase, createNew = false) => {
    setBusy(true);
    setError('');
    const actionKey = `${scopeKey}/${phase}`;
    const requestId = requests.current[actionKey] ||= crypto.randomUUID();
    const scope = { propertyId: propertyScope, unitId: unitId ? Number(unitId) : undefined, leaseId: activeLeaseId, requestId };
    try {
      if (phase === 'report') {
        const report = await startConditionReport({ ...scope, inspectionDate: inspectionDate ? new Date(inspectionDate).toISOString() : null, generalNotes: reportDraft?.generalNotes || undefined });
        navigate(buildReportPath(report), { state: propertyOrigin });
      } else {
        if (activeLeaseId && !createNew) {
          const candidates = await listLinkableTransitionChecklists(activeLeaseId, phase);
          if (candidates.length) {
            setPendingLink({ phase, candidates });
            return;
          }
        }
        const record = await startTransitionChecklist({ ...scope, phase });
        clearChecklistIntent();
        openChecklist(record);
      }
    } catch (cause) {
      setError(errorText(cause));
    } finally {
      setBusy(false);
    }
  };

  return (
    <Stack spacing={2.5}>
      <Stack direction="row" justifyContent="space-between" alignItems="center" spacing={1}>
        <Typography variant="h3">{focusPhase && section === 'handoff' ? handoffTitle(focusPhase) : 'Checklists'}</Typography>
        {!embedded && <Button component={Link} to={checklistsPath}>All checklists</Button>}
      </Stack>
      <MainCard>
        <Stack spacing={2.5}>
          <Tabs value={section} onChange={(_, next) => { setSection(next); setError(''); }} variant="scrollable" aria-label="Checklist views">
            <Tab value="handoff" label="Move-in & move-out" disabled={busy} />
            <Tab value="reports" label="Condition reports" disabled={busy} />
          </Tabs>
          {!fixedProperty && propertiesError && <Alert severity="error" action={<Button color="inherit" onClick={propertiesRefetch}>Retry</Button>}>Could not load your properties.</Alert>}
          {leaseLookupFailed && <Alert severity="warning" action={<Button color="inherit" onClick={() => setRetry((value) => value + 1)}>Retry</Button>}>Could not load leases for this rental.</Alert>}
          {error && <Alert severity="error" action={<Button color="inherit" onClick={() => { setError(''); setRetry((value) => value + 1); }}>Retry loading</Button>}>{error}</Alert>}
          <Stack direction={{ xs: 'column', md: 'row' }} spacing={2}>
            {!fixedProperty && <Autocomplete fullWidth options={properties || []} value={property} getOptionLabel={propertyLabel}
              isOptionEqualToValue={(option, value) => option.id === value.id} loading={isLoading} disabled={busy}
              onChange={(_, value) => { setPropertyId(value ? String(value.id) : ''); setUnitId(''); setLeaseId(''); setHome(null); setError(''); }}
              renderInput={(input) => <TextField {...input} label="Property" />} />}
            {property && requiresUnit && <TextField select fullWidth label="Unit" value={units.some((unit) => String(unit.id) === unitId) ? unitId : ''}
              disabled={busy || !units.length} onChange={(event) => { setUnitId(event.target.value); setLeaseId(''); }}>
              {units.map((unit) => <MenuItem key={unit.id} value={String(unit.id)}>{unit.name || `Unit ${unit.id}`}</MenuItem>)}
            </TextField>}
            {ready && !leaseLookupFailed && <TextField select fullWidth label="Lease (optional)" value={activeLeaseId ? String(activeLeaseId) : ''}
              disabled={busy} onChange={(event) => setLeaseId(event.target.value)}>
              <MenuItem value="">No lease selected</MenuItem>
              {leaseOptions.map(({ lease }) => <MenuItem key={lease.id} value={String(lease.id)}>{leaseDates(lease) || `Lease ${lease.id}`}</MenuItem>)}
            </TextField>}
          </Stack>
          {!fixedProperty && !isLoading && !propertiesError && !properties?.length && <Box><Button component={Link} to={`/landlord/property-add-workflow${focusPhase === 'moveIn' ? `?intent=${MOVE_IN_INTENT}` : ''}`} variant="contained">Add a property</Button></Box>}
          {property && !homeReady && !error && <CircularProgress size={24} />}
          {homeReady && requiresUnit && !units.length && <Alert severity="info">Add a unit to this property before starting a checklist or report.</Alert>}
          {ready && (
            <>
              <Stack direction={{ xs: 'column', sm: 'row' }} spacing={1.5}>
                {section === 'handoff' ? ['moveIn', 'moveOut'].map((phase) => (
                  <Button key={phase} variant={(focusPhase || 'moveIn') === phase ? 'contained' : 'outlined'} disabled={busy} onClick={() => start(phase)}>
                    {`Start ${handoffTitle(phase).toLowerCase()}`}
                  </Button>
                )) : <>
                  <TextField type="datetime-local" label="Inspection date and time" size="small" value={inspectionDate} onChange={(event) => setInspectionDate(event.target.value)} slotProps={{ inputLabel: { shrink: true } }} />
                  <Button variant="contained" disabled={busy} onClick={() => start('report')}>Start condition report</Button>
                </>}
              </Stack>
              <Divider />
              {!records ? !error && <CircularProgress size={24} /> : !records.length ? <Typography color="text.secondary">{section === 'handoff' ? 'No checklists for this rental yet.' : 'No condition reports for this rental yet.'}</Typography> : (
                <Stack divider={<Divider />}>
                  {records.map((record) => {
                    const report = section === 'reports';
                    const progress = report ? null : formatHandoffProgress(getHandoffItems(record));
                    return (
                      <Stack key={record.id} direction={{ xs: 'column', sm: 'row' }} alignItems={{ sm: 'center' }}>
                        <Button component={Link} to={report ? buildReportPath(record) : `${checklistsPath}/handoff/${record.id}`} state={propertyOrigin}
                          endIcon={<AppIcon name="arrowRight" size={16} />} sx={{ flex: 1, py: 1.5, justifyContent: 'space-between', textAlign: 'left' }}>
                          <Box>
                            <Typography variant="subtitle1">{report ? record.title || 'Condition report' : handoffTitle(record.phase)}</Typography>
                            <Typography variant="body2" color="text.secondary">{report ? [record.inspectionDate?.slice(0, 10), record.isCompleted ? 'Complete' : 'In progress'].filter(Boolean).join(' · ') : `${progress.done} of ${progress.total} complete`}</Typography>
                          </Box>
                        </Button>
                        {comparePaths.has(record.id) && <Button component={Link} to={comparePaths.get(record.id)} size="small">Compare reports</Button>}
                      </Stack>
                    );
                  })}
                </Stack>
              )}
            </>
          )}
        </Stack>
      </MainCard>
      {pendingLink && <LeaseChecklistLinkPrompt
        leaseId={activeLeaseId} phase={pendingLink.phase} initialCandidates={pendingLink.candidates}
        onClose={() => setPendingLink(null)} onLinked={openChecklist}
        onStartNew={() => { setPendingLink(null); void start(pendingLink.phase, true); }}
      />}
    </Stack>
  );
}

function HandoffDetail({ id }) {
  const navigate = useNavigate();
  const { state } = useLocation();
  const { currentOrganization } = useOrganization();
  const organizationId = currentOrganization?.id ?? currentOrganization?.Id;
  const [record, setRecord] = useState(null);
  const [reports, setReports] = useState(null);
  const [candidate, setCandidate] = useState('');
  const [notApplicable, setNotApplicable] = useState(null);
  const [handoffDialog, setHandoffDialog] = useState(null);
  const [reason, setReason] = useState('');
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState('');
  const [retry, setRetry] = useState(0);

  useEffect(() => {
    let active = true;
    getTransitionChecklist(id).then((current) => { if (active) setRecord(current); })
      .catch((cause) => { if (active) setError(errorText(cause)); });
    return () => { active = false; };
  }, [id, retry]);

  useEffect(() => {
    if (!organizationId) return;
    const refresh = ({ detail }) => {
      if (detail?.organizationId === String(organizationId) && detail.handoffId === String(id)) setRetry((count) => count + 1);
    };
    window.addEventListener(WREN_HANDOFF_CHECKLIST_CHANGED_EVENT, refresh);
    return () => window.removeEventListener(WREN_HANDOFF_CHECKLIST_CHANGED_EVENT, refresh);
  }, [id, organizationId]);

  const perform = async (operation, handle = setRecord) => {
    setBusy(true);
    setError('');
    try { handle(await operation()); } catch (cause) { setError(errorText(cause)); } finally { setBusy(false); }
  };

  const linkReport = (reportId) => perform(() => linkConditionReport(id, reportId), (updated) => {
    setRecord(updated);
    navigate(buildReportPath(updated.conditionReport, id), { state });
  });
  const showReports = () => perform(() => listConditionReports({ propertyId: record.propertyId, unitId: record.unitId || undefined }), (list) => {
    setCandidate('');
    setReports(list.filter((report) => !record.leaseId || !report.leaseId || String(record.leaseId) === String(report.leaseId)));
  });
  const items = record ? getHandoffItems(record) : [];
  const progress = formatHandoffProgress(items);
  const moveIn = record?.phase === 'moveIn';
  const schedule = moveIn ? record.handoffSchedule : null;
  const tenantNames = moveIn ? (record.handoffRecipients ?? []).map(({ name }) => name).filter(Boolean).join(', ') : '';
  const leaseStartDate = moveIn && record.leaseStartDate ? format(parseISO(record.leaseStartDate.slice(0, 10)), 'MMM d, yyyy') : '';
  const backPath = state?.fromPropertyChecklists && record ? `/landlord/property/${record.propertyId}?tab=checklists` : checklistsPath;

  const reportActions = record?.conditionReport ? (
    <>
      <Button component={Link} to={buildReportPath(record.conditionReport, id)} state={state}>
        {record.conditionReport.isCompleted ? 'View report' : 'Continue report'}
      </Button>
      <Button disabled={busy} onClick={() => perform(() => detachConditionReport(id))}>Detach report</Button>
    </>
  ) : (
    <>
      <Button disabled={busy} onClick={() => linkReport()}>Start report</Button>
      <Button disabled={busy} onClick={showReports}>Use existing report</Button>
    </>
  );
  const reportPicker = !record?.conditionReport && reports && (reports.length ? (
    <Stack direction={{ xs: 'column', sm: 'row' }} spacing={1}>
      <TextField select size="small" fullWidth label="Condition report" value={candidate} disabled={busy} onChange={(event) => setCandidate(event.target.value)}>
        {reports.map((report) => <MenuItem key={report.id} value={String(report.id)}>{report.title} {report.inspectionDate?.slice(0, 10)}</MenuItem>)}
      </TextField>
      <Button disabled={busy || !candidate} onClick={() => linkReport(Number(candidate))}>Link report</Button>
    </Stack>
  ) : <Typography color="text.secondary" variant="body2">No eligible reports for this rental.</Typography>);

  const markApplicable = (item) => {
    if (item.status === 'notApplicable') return perform(() => saveTransitionItem(id, item.key, 'pending'));
    setError('');
    setReason('');
    setNotApplicable(item);
  };

  const renderMoveInTask = (item) => {
    if (item.key === 'confirm-handoff') {
      const controlId = `move-in-${id}-${item.key}`;
      const canEmailPickup = schedule && record.handoffRecipients?.length > 0 && ['notSent', 'failed'].includes(schedule.emailStatus);
      const openSchedule = () => setHandoffDialog('schedule');
      return (
        <MoveInTaskRow
          key={item.key}
          title="Confirm handoff"
          controlId={controlId}
          disabled={busy}
          onActivate={openSchedule}
          indicator={
            <ButtonBase
              id={controlId}
              type="button"
              aria-label={schedule ? 'Edit key pickup' : 'Schedule key pickup'}
              disabled={busy}
              onClick={openSchedule}
              sx={{
                p: 0.5,
                borderRadius: 1,
                '&:hover': { bgcolor: 'action.hover' },
                '&.Mui-focusVisible': { outline: '2px solid', outlineColor: 'primary.main' }
              }}
            >
              <MoveInTaskSquare status={item.status} />
            </ButtonBase>
          }
          actions={
            canEmailPickup && (
              <Button size="small" disabled={busy} onClick={() => setHandoffDialog('email')}>
                {schedule.emailStatus === 'failed' ? 'Retry email' : 'Email details'}
              </Button>
            )
          }
        >
          {schedule ? (
            <>
              <Typography variant="body2" color="text.secondary">{formatZonedDateTime(schedule.pickupAt, schedule.timeZone)} · {schedule.location}</Typography>
              {schedule.instructions && <Typography variant="body2" color="text.secondary" sx={{ whiteSpace: 'pre-wrap' }}>{schedule.instructions}</Typography>}
              <Typography variant="caption" color={schedule.emailStatus === 'failed' ? 'error.main' : 'text.secondary'}>{emailStatusLabels[schedule.emailStatus]}</Typography>
            </>
          ) : <Typography variant="body2" color="text.secondary">Choose when and where the tenant will pick up their keys.</Typography>}
        </MoveInTaskRow>
      );
    }
    if (item.key === 'condition-report') {
      const report = record.conditionReport;
      return (
        <MoveInReportTaskRow
          key={item.key}
          status={item.status}
          percent={getConditionReportPercent(report)}
          reportTitle={report?.title}
          to={report ? buildReportPath(report, id) : undefined}
          state={state}
          onStart={() => linkReport()}
          busy={busy}
        />
      );
    }

    const task = moveInTasks[item.key];
    const controlId = `move-in-${id}-${item.key}`;
    const checked = item.status === 'done';
    const disabled = busy || item.status === 'notApplicable';
    const setChecked = (value) => perform(() => saveTransitionItem(id, item.key, value ? 'done' : 'pending'));
    return (
      <MoveInTaskRow
        key={item.key}
        id={`${controlId}-title`}
        title={task?.label || item.label}
        controlId={controlId}
        disabled={disabled}
        onActivate={() => setChecked(!checked)}
        indicator={
          <Checkbox
            id={controlId}
            size="small"
            sx={{ p: 0.5 }}
            slotProps={{ input: { 'aria-labelledby': `${controlId}-title` } }}
            checked={checked}
            disabled={disabled}
            onChange={(_, value) => setChecked(value)}
          />
        }
        actions={item.allowNotApplicable && (
          <Button size="small" disabled={busy} onClick={() => markApplicable(item)}>
            {item.status === 'notApplicable' ? 'Mark applicable' : 'Not applicable'}
          </Button>
        )}
      >
        {task?.description && <Typography variant="body2" color="text.secondary">{task.description}</Typography>}
        {item.notApplicableReason && <Typography variant="body2" color="text.secondary">{item.notApplicableReason}</Typography>}
      </MoveInTaskRow>
    );
  };

  return (
    <Stack spacing={2.5} sx={moveIn ? { width: '100%', maxWidth: 960 } : undefined}>
      {moveIn ? (
        <MoveInChecklistHeader
          backPath={backPath}
          property={record.propertyName || record.propertyAddress || `Property ${record.propertyId}`}
          rentalDetails={[record.unitName, tenantNames, leaseStartDate ? `Lease starts ${leaseStartDate}` : record.leaseId && `Lease ${record.leaseId}`].filter(Boolean).join(' · ')}
          progress={progress}
        />
      ) : <PageBreadcrumbs items={[{ label: 'Checklists', path: backPath }, { label: record ? handoffTitle(record.phase) : 'Checklist' }]} />}
      {error && <Alert severity="error" action={!record && <Button color="inherit" onClick={() => { setError(''); setRetry((value) => value + 1); }}>Retry</Button>}>{error}</Alert>}
      {!record ? !error && <CircularProgress size={24} /> : moveIn ? (
        <Box component="section" aria-label="Move-in tasks">
          <Box component="ul" sx={{ listStyle: 'none', m: 0, p: 0 }}>
            {items.map(renderMoveInTask)}
          </Box>
        </Box>
      ) : (
        <MainCard title={handoffTitle(record.phase)}>
          <Stack spacing={2}>
            <Typography color="text.secondary">{[record.propertyName, record.unitName, record.leaseId && `Lease ${record.leaseId}`].filter(Boolean).join(' · ')}</Typography>
            <Typography variant="body2">{progress.done} of {progress.total} complete</Typography>
            <LinearProgress variant="determinate" value={progress.percent} aria-label="Checklist progress" />
            <Stack divider={<Divider />}>
              {items.map((item) => item.key === 'condition-report' ? (
                <Stack key={item.key} spacing={1} sx={{ py: 1.5 }}>
                  <Stack direction="row" alignItems="center" spacing={1}>
                    <Box sx={{ color: item.status === 'done' ? 'success.main' : 'primary.main', display: 'flex' }}><AppIcon name="checklists" size={20} /></Box>
                    <Typography>{item.label}</Typography>
                    {item.status === 'done' && <Typography variant="caption" color="success.main">Complete</Typography>}
                  </Stack>
                  <Stack direction="row" spacing={1} flexWrap="wrap">{reportActions}</Stack>
                  {reportPicker}
                </Stack>
              ) : (
                <Stack key={item.key} direction={{ xs: 'column', sm: 'row' }} alignItems={{ sm: 'center' }} justifyContent="space-between" sx={{ py: 0.75 }}>
                  <FormControlLabel
                    sx={{ m: 0 }}
                    label={item.label}
                    control={<Checkbox checked={item.status === 'done'} disabled={busy || item.status === 'notApplicable'}
                      onChange={(_, checked) => perform(() => saveTransitionItem(id, item.key, checked ? 'done' : 'pending'))} />}
                  />
                  {item.notApplicableReason && <Typography variant="body2" color="text.secondary">{item.notApplicableReason}</Typography>}
                  {item.allowNotApplicable && <Button size="small" disabled={busy} onClick={() => markApplicable(item)}>
                    {item.status === 'notApplicable' ? 'Mark applicable' : 'Not applicable'}
                  </Button>}
                </Stack>
              ))}
            </Stack>
          </Stack>
        </MainCard>
      )}
      {handoffDialog && (
        <MoveInHandoffDrawer
          record={record}
          reviewEmail={handoffDialog === 'email'}
          onSave={async (details) => {
            const updated = await saveHandoffSchedule(id, details);
            setRecord(updated);
            return updated;
          }}
          onEmail={async (scheduleRevision) => {
            const updated = await emailHandoffSchedule(id, scheduleRevision);
            setRecord(updated);
            return updated;
          }}
          onClose={() => setHandoffDialog(null)}
        />
      )}
      <Dialog open={Boolean(notApplicable)} onClose={() => !busy && setNotApplicable(null)} fullWidth maxWidth="xs">
        <DialogTitle>Mark task not applicable</DialogTitle>
        <DialogContent>
          {notApplicable && error && <Alert severity="error" sx={{ mb: 2 }}>{error}</Alert>}
          <Typography sx={{ mb: 2 }}>{notApplicable?.label}</Typography>
          <TextField fullWidth label="Reason (optional)" value={reason} onChange={(event) => setReason(event.target.value)} disabled={busy} slotProps={{ htmlInput: { maxLength: 500 } }} />
        </DialogContent>
        <DialogActions>
          <Button disabled={busy} onClick={() => setNotApplicable(null)}>Cancel</Button>
          <Button variant="contained" disabled={busy} onClick={() => perform(() => saveTransitionItem(id, notApplicable.key, 'notApplicable', reason.trim() || undefined), (updated) => { setRecord(updated); setNotApplicable(null); })}>Save</Button>
        </DialogActions>
      </Dialog>
    </Stack>
  );
}
