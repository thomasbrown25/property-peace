import { useId, useState } from 'react';
import { Alert, Box, Button, CircularProgress, Dialog, DialogActions, DialogContent, DialogTitle, MenuItem, Stack, TextField, Typography } from '@mui/material';
import useSWR from 'swr';
import { openSnackbar } from 'api/snackbar';
import { linkTransitionChecklistLease, listLinkableTransitionChecklists } from 'api/leaseTransitionChecklists';
import { useOrganization } from 'contexts/OrganizationContext';
import { formatHandoffProgress, getHandoffItems, handoffTitle } from 'utils/leaseTransitionChecklists.mjs';

const dateFormat = new Intl.DateTimeFormat(undefined, { dateStyle: 'medium', timeStyle: 'short' });

function checklistLabel(checklist) {
  const date = new Date(checklist.createdAt);
  const started = checklist.createdAt && Number.isFinite(date.valueOf()) ? dateFormat.format(date) : `Checklist ${checklist.id}`;
  const { done, total } = formatHandoffProgress(getHandoffItems(checklist));
  const report = checklist.conditionReportId ? ' · Condition report attached' : '';
  return `${started} · ${done} of ${total} tasks done${report}`;
}

export default function LeaseChecklistLinkPrompt({ leaseId, phase = 'moveIn', initialCandidates, onClose, onLinked, onStartNew }) {
  const titleId = useId();
  const title = `Link an existing ${handoffTitle(phase).toLowerCase()}`;
  const successMessage = `${handoffTitle(phase)} linked.`;
  const { currentOrganization } = useOrganization();
  const organizationId = currentOrganization?.id ?? currentOrganization?.Id;
  const { data, error, isLoading, mutate } = useSWR(
    !initialCandidates && organizationId && leaseId ? ['linkable-transition-checklists', organizationId, leaseId, phase] : null,
    () => listLinkableTransitionChecklists(leaseId, phase),
    { revalidateOnFocus: false, revalidateOnReconnect: false, shouldRetryOnError: false }
  );
  const [selectedId, setSelectedId] = useState('');
  const [linking, setLinking] = useState(false);
  const [linkError, setLinkError] = useState('');
  const [linked, setLinked] = useState(false);
  const candidates = initialCandidates ?? data ?? [];
  const selected = candidates.find((checklist) => String(checklist.id) === selectedId) ??
    (candidates.length === 1 ? candidates[0] : null);

  const link = async () => {
    if (!selected || linking) return;
    setLinking(true);
    setLinkError('');
    try {
      const checklist = await linkTransitionChecklistLease(selected.id, leaseId);
      setLinked(true);
      if (!initialCandidates) void mutate([], { revalidate: false });
      if (onClose) {
        openSnackbar({ open: true, message: successMessage, variant: 'alert', alert: { color: 'success' } });
        onClose();
      }
      onLinked?.(checklist);
    } catch (failure) {
      setLinkError(failure?.response?.data?.message ?? 'Could not link the checklist. Try again.');
    } finally {
      setLinking(false);
    }
  };

  if (linked) return <Alert severity="success" role="status">{successMessage}</Alert>;
  if (!onClose && isLoading) return <CircularProgress size={20} aria-label="Checking for existing checklists" />;
  if (!error && !candidates.length) return null;

  const fields = error ? (
    <Alert severity="warning" action={<Button color="inherit" onClick={() => void mutate()}>Retry</Button>}>
      Could not check for existing checklists.
    </Alert>
  ) : (
    <Stack spacing={2}>
      <Typography color="text.secondary">Bring this unit’s checklist, task progress, and condition report into the lease.</Typography>
      <TextField
        select
        fullWidth
        label={handoffTitle(phase)}
        value={selected ? String(selected.id) : ''}
        disabled={linking}
        onChange={(event) => { setSelectedId(event.target.value); setLinkError(''); }}
      >
        {candidates.map((checklist) => <MenuItem key={checklist.id} value={String(checklist.id)}>{checklistLabel(checklist)}</MenuItem>)}
      </TextField>
      {linkError && <Alert severity="error">{linkError}</Alert>}
    </Stack>
  );
  const linkButton = !error && (
    <Button variant="contained" onClick={link} disabled={!selected || linking}>
      {linking ? 'Linking…' : 'Link checklist'}
    </Button>
  );

  return onClose ? (
    <Dialog open onClose={linking ? undefined : onClose} fullWidth maxWidth="sm" aria-labelledby={titleId}>
      <DialogTitle id={titleId}>{title}</DialogTitle>
      <DialogContent dividers>{fields}</DialogContent>
      <DialogActions>
        <Button onClick={onClose} disabled={linking}>{onStartNew ? 'Cancel' : 'Later'}</Button>
        {onStartNew && <Button onClick={onStartNew} disabled={linking}>Start new checklist</Button>}
        {linkButton}
      </DialogActions>
    </Dialog>
  ) : (
    <Box component="section" aria-labelledby={titleId} sx={{ border: 1, borderColor: 'divider', borderRadius: 1, p: 2 }}>
      <Stack spacing={2}>
        <Typography variant="subtitle1" id={titleId}>{title}</Typography>
        {fields}
        {linkButton && <Box>{linkButton}</Box>}
      </Stack>
    </Box>
  );
}
