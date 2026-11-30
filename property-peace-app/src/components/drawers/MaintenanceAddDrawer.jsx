import { useEffect, useRef, useState } from 'react';
import PropTypes from 'prop-types';
import { Alert, Box, Button, CircularProgress, FormLabel, IconButton, MenuItem, Stack, TextField, Toolbar, Typography } from '@mui/material';
import { CloseOutlined, CloudUploadOutlined, DeleteOutlined } from '@ant-design/icons';
import ThemeAdaptiveDrawer from 'components/drawers/shared/ThemeAdaptiveDrawer';
import { useOrganization } from 'contexts/OrganizationContext';
import useFetchProperties from 'hooks/useFetchProperties';
import { maintenanceProblemMessage, maintenanceWorkflowAPI } from 'api/maintenanceWorkflow';
import { createEvidenceUploadEntries, evidenceSelection, MAINTENANCE_EVIDENCE_TYPES, uploadPendingEvidence } from 'utils/maintenanceWorkflow';
import { maintenancePriorityOptions } from 'utils/models';
import { isDetachedSingleUnitType } from 'utils/propertyType';

const PHOTO_TYPES = MAINTENANCE_EVIDENCE_TYPES.filter((type) => type.startsWith('image/'));
const selectProps = (labelId) => ({
  select: {
    labelId,
    MenuProps: {
      slotProps: { paper: { sx: { bgcolor: 'background.paper', border: 1, borderColor: 'divider', borderRadius: 1 } } }
    }
  }
});

export default function MaintenanceAddDrawer({ initialValues, onClose, onAddSuccess }) {
  const { currentOrganization } = useOrganization();
  const { properties, isLoading, propertiesError, propertiesRefetch } = useFetchProperties();
  const [propertyId, setPropertyId] = useState(() => String(initialValues?.propertyId ?? ''));
  const [unitId, setUnitId] = useState(() => initialValues?.unitId ? String(initialValues.unitId) : null);
  const [title, setTitle] = useState(() => initialValues?.title?.slice(0, 100) ?? '');
  const [description, setDescription] = useState(() => initialValues?.description?.slice(0, 4000) ?? '');
  const [location, setLocation] = useState(() => initialValues?.location?.slice(0, 500) ?? '');
  const [priority, setPriority] = useState(initialValues?.priority ?? 'medium');
  const [photos, setPhotos] = useState([]);
  const [created, setCreated] = useState(null);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState('');
  const [refreshFailed, setRefreshFailed] = useState(false);
  const submitting = useRef(false);
  const fileInput = useRef(null);
  const previews = useRef(new Set());

  useEffect(() => {
    const urls = previews.current;
    return () => urls.forEach((url) => URL.revokeObjectURL(url));
  }, []);

  const property = properties?.find((item) => String(item.id) === propertyId);
  const units = property?.units ?? [];
  const showUnit = units.length > 1 || (units.length === 1 && !isDetachedSingleUnitType(property.propertyType));
  const initialUnitName = propertyId === String(initialValues?.propertyId) ? initialValues?.unitName?.trim().toLowerCase() : null;
  const selectedUnit = showUnit
    ? units.find((unit) => unitId === null ? initialUnitName && unit.name?.trim().toLowerCase() === initialUnitName : String(unit.id) === unitId)
    : units[0];
  const canSubmit = !isLoading && property && title.trim() && description.trim();
  const failedPhotos = photos.filter((photo) => photo.status === 'failed');

  const close = () => {
    if (!submitting.current) onClose();
  };

  const addPhotos = (event) => {
    const files = Array.from(event.target.files ?? []);
    event.target.value = '';
    if (files.some((file) => !PHOTO_TYPES.includes(file.type))) {
      setError('Choose JPEG, PNG, or WebP photos.');
      return;
    }
    const selection = evidenceSelection(photos, files);
    setError(selection.errors.join(' '));
    const entries = createEvidenceUploadEntries(selection.accepted).map((entry) => {
      const preview = URL.createObjectURL(entry.file);
      previews.current.add(preview);
      return { ...entry, preview };
    });
    setPhotos((current) => [...current, ...entries]);
  };

  const removePhoto = (photo) => {
    URL.revokeObjectURL(photo.preview);
    previews.current.delete(photo.preview);
    setPhotos((current) => current.filter((entry) => entry !== photo));
  };

  const uploadPhotos = async ({ id, requestOptions }) => {
    const next = await uploadPendingEvidence(photos, (file, key) =>
      maintenanceWorkflowAPI.uploadAttachment(id, 'Intake', file, key, requestOptions)
    );
    setPhotos(next);
  };

  const submit = async (event) => {
    event.preventDefault();
    if (!canSubmit || created || submitting.current) return;
    submitting.current = true;
    setBusy(true);
    setError('');
    try {
      const organizationId = currentOrganization?.id ?? currentOrganization?.Id;
      const requestOptions = organizationId ? { headers: { 'X-Organization-Id': String(organizationId) } } : undefined;
      const request = await maintenanceWorkflowAPI.create({
        propertyId: property.id,
        unitId: selectedUnit?.id ?? null,
        title: title.trim(),
        description: description.trim(),
        location: location.trim(),
        priority,
        hasPhotos: photos.length > 0
      }, undefined, requestOptions);
      const receipt = { id: request.id, requestOptions };
      setCreated(receipt);
      await uploadPhotos(receipt);
      try {
        await onAddSuccess?.();
      } catch {
        setRefreshFailed(true);
      }
    } catch (cause) {
      setError(maintenanceProblemMessage(cause, 'The request could not be saved. Try again.'));
    } finally {
      submitting.current = false;
      setBusy(false);
    }
  };

  const retryPhotos = async () => {
    if (submitting.current) return;
    submitting.current = true;
    setBusy(true);
    try {
      await uploadPhotos(created);
    } finally {
      submitting.current = false;
      setBusy(false);
    }
  };

  return (
    <ThemeAdaptiveDrawer
      open
      onClose={close}
      slotProps={{ paper: { role: 'dialog', 'aria-modal': true, 'aria-labelledby': 'new-maintenance-request-title', sx: { width: { xs: '100%', sm: 520 } } } }}
    >
      <Box component="form" onSubmit={submit} sx={{ display: 'flex', flexDirection: 'column', flex: 1, minHeight: 0 }}>
        <Toolbar sx={{ justifyContent: 'space-between', gap: 2, borderBottom: 1, borderColor: 'divider' }}>
          <Typography id="new-maintenance-request-title" component="h2" variant="h6" fontWeight={700}>
            New maintenance request
          </Typography>
          <IconButton aria-label="Close new maintenance request" onClick={close} disabled={busy} size="small">
            <CloseOutlined />
          </IconButton>
        </Toolbar>

        <Box sx={{ flex: 1, overflowY: 'auto', p: 3 }}>
          <Stack spacing={2}>
            {created ? (
              <>
                <Alert severity="success">Maintenance request created.</Alert>
                {refreshFailed && <Alert severity="warning">Refresh the page to see the new request.</Alert>}
                {failedPhotos.length > 0 && (
                  <Alert severity="warning" action={<Button size="small" onClick={retryPhotos} disabled={busy}>Retry</Button>}>
                    Couldn’t upload {failedPhotos.map(({ file }) => file.name).join(', ')}.
                  </Alert>
                )}
              </>
            ) : (
              <>
                {error && <Alert severity="error">{error}</Alert>}
                {propertiesError && (
                  <Alert severity="error" action={<Button size="small" onClick={propertiesRefetch}>Retry</Button>}>
                    Properties couldn’t be loaded.
                  </Alert>
                )}
                <Stack spacing={0.75}>
                  <FormLabel id="maintenance-property-label" required>Property</FormLabel>
                  <TextField
                    id="maintenance-property"
                    select
                    size="small"
                    required
                    value={property ? propertyId : ''}
                    disabled={busy || isLoading || !properties?.length}
                    onChange={(event) => { setPropertyId(event.target.value); setUnitId(''); }}
                    slotProps={selectProps('maintenance-property-label')}
                    helperText={isLoading ? 'Loading properties…' : undefined}
                  >
                    {properties?.map((item) => (
                      <MenuItem key={item.id} value={String(item.id)}>{item.name || item.streetAddress}</MenuItem>
                    ))}
                  </TextField>
                </Stack>
                {showUnit && (
                  <Stack spacing={0.75}>
                    <FormLabel id="maintenance-unit-label">Unit</FormLabel>
                    <TextField
                      id="maintenance-unit"
                      select
                      size="small"
                      value={selectedUnit ? String(selectedUnit.id) : 'property'}
                      disabled={busy}
                      onChange={(event) => setUnitId(event.target.value)}
                      slotProps={selectProps('maintenance-unit-label')}
                    >
                      <MenuItem value="property">Entire property or common area</MenuItem>
                      {units.map((unit) => <MenuItem key={unit.id} value={String(unit.id)}>{unit.name || `Unit ${unit.id}`}</MenuItem>)}
                    </TextField>
                  </Stack>
                )}
                <Stack spacing={0.75}>
                  <FormLabel htmlFor="maintenance-title" required>Title</FormLabel>
                  <TextField id="maintenance-title" size="small" required value={title} onChange={(event) => setTitle(event.target.value)} disabled={busy} slotProps={{ htmlInput: { maxLength: 100 } }} />
                </Stack>
                <Stack spacing={0.75}>
                  <FormLabel id="maintenance-priority-label">Priority</FormLabel>
                  <TextField id="maintenance-priority" select size="small" value={priority} onChange={(event) => setPriority(event.target.value)} disabled={busy} slotProps={selectProps('maintenance-priority-label')}>
                    {maintenancePriorityOptions.map(({ value, label }) => <MenuItem key={value} value={value}>{label}</MenuItem>)}
                  </TextField>
                </Stack>
                <Stack spacing={0.75}>
                  <FormLabel htmlFor="maintenance-location">Location (optional)</FormLabel>
                  <TextField id="maintenance-location" size="small" value={location} onChange={(event) => setLocation(event.target.value)} disabled={busy} placeholder="For example, under the kitchen sink" slotProps={{ htmlInput: { maxLength: 500 } }} />
                </Stack>
                <Stack spacing={0.75}>
                  <FormLabel htmlFor="maintenance-description" required>Description</FormLabel>
                  <TextField id="maintenance-description" size="small" multiline minRows={4} required value={description} onChange={(event) => setDescription(event.target.value)} disabled={busy} slotProps={{ htmlInput: { maxLength: 4000 } }} />
                </Stack>
                <Stack spacing={0.75}>
                  <FormLabel htmlFor="maintenance-photos">Photos (optional)</FormLabel>
                  <input id="maintenance-photos" hidden ref={fileInput} type="file" multiple accept={PHOTO_TYPES.join(',')} onChange={addPhotos} disabled={busy} />
                  <Button
                    variant="outlined"
                    aria-describedby="maintenance-photos-help"
                    startIcon={<CloudUploadOutlined />}
                    onClick={() => fileInput.current?.click()}
                    disabled={busy}
                    sx={{ alignSelf: 'flex-start' }}
                  >
                    Add photos
                  </Button>
                  <Typography id="maintenance-photos-help" variant="caption" color="text.secondary">Up to 10 JPEG, PNG, or WebP photos, 10 MB each.</Typography>
                  {photos.map((photo) => (
                    <Stack key={photo.idempotencyKey} direction="row" spacing={1.5} alignItems="center">
                      <Box component="img" src={photo.preview} alt="" sx={{ width: 44, height: 44, objectFit: 'cover', borderRadius: 1 }} />
                      <Typography variant="body2" noWrap sx={{ flex: 1 }}>{photo.file.name}</Typography>
                      <IconButton size="small" aria-label={`Remove ${photo.file.name}`} onClick={() => removePhoto(photo)} disabled={busy}>
                        <DeleteOutlined />
                      </IconButton>
                    </Stack>
                  ))}
                </Stack>
              </>
            )}
          </Stack>
        </Box>

        <Stack direction="row" spacing={1} justifyContent="flex-end" sx={{ flexShrink: 0, px: 3, py: 2, borderTop: 1, borderColor: 'divider' }}>
          {created ? (
            <Button variant="contained" onClick={close} disabled={busy}>Done</Button>
          ) : (
            <>
              <Button onClick={close} disabled={busy}>Cancel</Button>
              <Button type="submit" variant="contained" disabled={!canSubmit || busy} startIcon={busy ? <CircularProgress size={16} color="inherit" /> : undefined}>
                {busy ? 'Creating…' : 'Create request'}
              </Button>
            </>
          )}
        </Stack>
      </Box>
    </ThemeAdaptiveDrawer>
  );
}

MaintenanceAddDrawer.propTypes = {
  initialValues: PropTypes.shape({
    propertyId: PropTypes.oneOfType([PropTypes.number, PropTypes.string]),
    unitId: PropTypes.oneOfType([PropTypes.number, PropTypes.string]),
    unitName: PropTypes.string,
    title: PropTypes.string,
    description: PropTypes.string,
    priority: PropTypes.string,
    location: PropTypes.string
  }),
  onClose: PropTypes.func.isRequired,
  onAddSuccess: PropTypes.func
};
