import { useState } from 'react';
import { CloseOutlined } from '@ant-design/icons';
import PropTypes from 'prop-types';
import { Alert, Box, Button, FormLabel, IconButton, MenuItem, Stack, TextField, Toolbar, Typography } from '@mui/material';
import ThemeAdaptiveDrawer from 'components/drawers/shared/ThemeAdaptiveDrawer';
import { buildTimezoneOptions, getBrowserTimezone } from 'utils/browserTimezone';
import { formatZonedDateTime, toUtcIso } from 'utils/leads';

const recipientEmailSet = (recipients) => (recipients ?? []).map(({ email }) => email.toLowerCase()).sort().join('\n');

export default function MoveInHandoffDrawer({ record, reviewEmail = false, onSave, onEmail, onClose }) {
  const schedule = record.handoffSchedule;
  const recipients = record.handoffRecipients ?? [];
  const [pickupLocalDateTime, setPickupLocalDateTime] = useState(schedule?.pickupLocalDateTime?.slice(0, 16) ?? '');
  const [timeZone, setTimeZone] = useState(schedule?.timeZone || record.propertyTimeZone || getBrowserTimezone());
  const [location, setLocation] = useState(schedule?.location ?? record.propertyAddress ?? '');
  const [instructions, setInstructions] = useState(schedule?.instructions ?? '');
  const [preview, setPreview] = useState(reviewEmail);
  const [saved, setSaved] = useState(Boolean(schedule));
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState('');

  const pickupAt = toUtcIso(pickupLocalDateTime, timeZone);
  const ready = Boolean(pickupAt && location.trim());
  const emailAvailable = recipients.length > 0 && (!saved || ['notSent', 'failed'].includes(schedule?.emailStatus ?? 'notSent'));
  const update = (setter) => (event) => {
    setter(event.target.value);
    setSaved(false);
    setError('');
  };

  const submit = async (event) => {
    event.preventDefault();
    if (!ready || busy || (preview && !emailAvailable)) return;

    setBusy(true);
    setError('');
    let appointmentSaved = saved;
    let scheduleRevision = schedule?.revision;
    try {
      if (!appointmentSaved) {
        const updated = await onSave({
          expectedScheduleRevision: schedule?.revision ?? null,
          pickupLocalDateTime,
          timeZone,
          location: location.trim(),
          instructions: instructions.trim()
        });
        scheduleRevision = updated.handoffSchedule?.revision;
        appointmentSaved = true;
        setSaved(true);
        if (preview && recipientEmailSet(recipients) !== recipientEmailSet(updated.handoffRecipients)) {
          setError('Pickup details were saved. The recipients changed. Review the updated recipients before sending.');
          return;
        }
      }
      if (preview) {
        const emailed = await onEmail(scheduleRevision);
        if (emailed.handoffSchedule?.emailStatus === 'failed') {
          setError('Pickup details were saved. The email could not be sent. Try again.');
          return;
        }
      }
      onClose();
    } catch (cause) {
      const message = (cause?.status ?? cause?.response?.status) === 409
        ? 'Refresh the checklist and review the current pickup details before trying again.'
        : cause?.response?.data?.message || cause?.message || 'Please try again.';
      setError(appointmentSaved && preview ? `Pickup details were saved. ${message}` : message);
    } finally {
      setBusy(false);
    }
  };

  return (
    <ThemeAdaptiveDrawer
      open
      onClose={busy ? undefined : onClose}
      slotProps={{ paper: { role: 'dialog', 'aria-modal': true, 'aria-labelledby': 'move-in-handoff-title', sx: { width: { xs: '100%', sm: 440 } } } }}
    >
      <Box component="form" onSubmit={submit} sx={{ display: 'flex', flexDirection: 'column', flex: 1, minHeight: 0 }}>
        <Toolbar sx={{ justifyContent: 'space-between', gap: 2, borderBottom: 1, borderColor: 'divider' }}>
          <Typography id="move-in-handoff-title" component="h2" variant="h6" fontWeight={700}>
            {preview ? 'Review key pickup email' : schedule ? 'Edit key pickup' : 'Schedule key pickup'}
          </Typography>
          <IconButton type="button" aria-label="Close key pickup drawer" onClick={onClose} disabled={busy} size="small">
            <CloseOutlined />
          </IconButton>
        </Toolbar>
        <Box sx={{ flex: 1, overflowY: 'auto', p: 3 }}>
          <Stack spacing={2}>
            {error && <Alert severity="error">{error}</Alert>}
            {preview ? (
              <>
                <Box>
                  <Typography variant="subtitle2">Recipients</Typography>
                  {recipients.map(({ email, name }) => (
                    <Typography key={email} variant="body2" color="text.secondary" sx={{ overflowWrap: 'anywhere' }}>
                      {name ? `${name} (${email})` : email}
                    </Typography>
                  ))}
                </Box>
                <Box sx={{ p: 2, border: 1, borderColor: 'divider', borderRadius: 1 }}>
                  <Typography variant="subtitle2">Move-in key pickup</Typography>
                  <Typography variant="body2" sx={{ mt: 0.5 }}>{formatZonedDateTime(pickupAt, timeZone)}</Typography>
                  <Typography variant="body2" sx={{ overflowWrap: 'anywhere' }}>{location.trim()}</Typography>
                  {instructions.trim() && <Typography variant="body2" sx={{ mt: 1, whiteSpace: 'pre-wrap', overflowWrap: 'anywhere' }}>{instructions.trim()}</Typography>}
                </Box>
              </>
            ) : (
              <>
                <Stack spacing={0.75}>
                  <FormLabel required htmlFor="pickup-date-time">Pickup date and time</FormLabel>
                  <TextField
                    id="pickup-date-time"
                    required
                    size="small"
                    type="datetime-local"
                    value={pickupLocalDateTime}
                    onChange={update(setPickupLocalDateTime)}
                    disabled={busy}
                    error={Boolean(pickupLocalDateTime && !pickupAt)}
                    helperText={pickupLocalDateTime && !pickupAt ? 'Choose a valid time in this time zone.' : undefined}
                  />
                </Stack>
                <Stack spacing={0.75}>
                  <FormLabel required id="pickup-time-zone-label">Time zone</FormLabel>
                  <TextField id="pickup-time-zone" required select size="small" value={timeZone} onChange={update(setTimeZone)} disabled={busy} slotProps={{ select: { labelId: 'pickup-time-zone-label' } }}>
                    {buildTimezoneOptions(timeZone).map(({ value, label }) => <MenuItem key={value} value={value}>{label}</MenuItem>)}
                  </TextField>
                </Stack>
                <Stack spacing={0.75}>
                  <FormLabel required htmlFor="pickup-location">Meeting location</FormLabel>
                  <TextField id="pickup-location" required size="small" value={location} onChange={update(setLocation)} disabled={busy} slotProps={{ htmlInput: { maxLength: 240 } }} />
                </Stack>
                <Stack spacing={0.75}>
                  <FormLabel htmlFor="pickup-instructions">Pickup instructions (optional)</FormLabel>
                  <TextField
                    id="pickup-instructions"
                    size="small"
                    multiline
                    minRows={2}
                    value={instructions}
                    onChange={update(setInstructions)}
                    disabled={busy}
                    slotProps={{ htmlInput: { maxLength: 1000 } }}
                  />
                </Stack>
                {!recipients.length && <Typography variant="body2" color="text.secondary">No tenant email is available for this checklist. You can still save the pickup details.</Typography>}
              </>
            )}
          </Stack>
        </Box>
        <Stack direction="row" spacing={1} useFlexGap sx={{ flexWrap: 'wrap', flexShrink: 0, justifyContent: 'flex-end', px: 3, py: 2, borderTop: 1, borderColor: 'divider' }}>
          {preview ? (
            <>
              <Button disabled={busy} onClick={() => { setPreview(false); setError(''); }}>Back</Button>
              <Button type="submit" variant="contained" disabled={!ready || busy || !emailAvailable}>{saved ? 'Send email' : 'Save and send email'}</Button>
            </>
          ) : (
            <>
              <Button disabled={busy} onClick={onClose}>Cancel</Button>
              <Button type="submit" variant="contained" disabled={!ready || busy}>Save</Button>
              {emailAvailable && <Button variant="outlined" disabled={!ready || busy} onClick={() => { setError(''); setPreview(true); }}>Review email</Button>}
            </>
          )}
        </Stack>
      </Box>
    </ThemeAdaptiveDrawer>
  );
}

MoveInHandoffDrawer.propTypes = {
  record: PropTypes.shape({
    handoffSchedule: PropTypes.shape({
      pickupLocalDateTime: PropTypes.string,
      timeZone: PropTypes.string,
      location: PropTypes.string,
      instructions: PropTypes.string,
      revision: PropTypes.string,
      emailStatus: PropTypes.string
    }),
    handoffRecipients: PropTypes.arrayOf(PropTypes.shape({ email: PropTypes.string.isRequired, name: PropTypes.string })),
    propertyAddress: PropTypes.string,
    propertyTimeZone: PropTypes.string
  }).isRequired,
  reviewEmail: PropTypes.bool,
  onSave: PropTypes.func.isRequired,
  onEmail: PropTypes.func.isRequired,
  onClose: PropTypes.func.isRequired
};
