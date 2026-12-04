import { useEffect, useState } from 'react';
import { Button, CircularProgress, Dialog, DialogActions, DialogContent, DialogTitle, Stack, TextField, Typography } from '@mui/material';
import { useDispatch, useSelector } from 'react-redux';
import { openSnackbar } from 'api/snackbar';
import axiosServices from 'utils/axios';
import { TENANT_ACTION_TYPES } from 'store/tenant/tenant.types';
import { selectProperty } from 'store/property/property.selector';
import useFetchTenants from 'hooks/useFetchTenants';

const emptyTenant = { firstname: '', lastname: '', email: '', phoneNumber: '' };
const emailPattern = /^[^\s@]+@[^\s@]+\.[^\s@]+$/;

export default function AddTenantDialog({ open, onClose, onSuccess, unitId = null, leaseId = null, property: propertyProp = null }) {
  const dispatch = useDispatch();
  const selectedProperty = useSelector(selectProperty);
  const effectiveProperty = propertyProp ?? selectedProperty;
  const { refetch } = useFetchTenants();
  const [tenantForm, setTenantForm] = useState(emptyTenant);
  const [isSaving, setIsSaving] = useState(false);

  useEffect(() => {
    if (!open) setTenantForm(emptyTenant);
  }, [open]);

  const handleClose = (_, reason) => {
    if (isSaving && ['backdropClick', 'escapeKeyDown'].includes(reason)) return;
    onClose();
  };

  const handleSubmit = async () => {
    const email = tenantForm.email.trim();
    const phoneNumber = tenantForm.phoneNumber.trim();
    if (!tenantForm.firstname.trim() || !tenantForm.lastname.trim()) {
      openSnackbar({ open: true, message: 'Please fill in First name and Last name', variant: 'alert', alert: { color: 'error' } });
      return;
    }
    if (!email && !phoneNumber) {
      openSnackbar({ open: true, message: 'Please provide an email address or phone number', variant: 'alert', alert: { color: 'error' } });
      return;
    }
    if (email && !emailPattern.test(email)) {
      openSnackbar({ open: true, message: 'Please enter a valid email address', variant: 'alert', alert: { color: 'error' } });
      return;
    }

    setIsSaving(true);
    try {
      const tenantPayload = {
        PropertyId: effectiveProperty?.id ?? effectiveProperty?.Id ?? null,
        UnitId: unitId || null,
        LeaseId: leaseId || null,
        Firstname: tenantForm.firstname.trim(),
        Lastname: tenantForm.lastname.trim(),
        Email: email || null,
        PhoneNumber: phoneNumber || null
      };
      const saveResponse = await axiosServices.post('/api/tenant', tenantPayload);
      const savedTenant = saveResponse.data?.data;
      if (!savedTenant) throw new Error('Failed to create tenant.');

      dispatch({ type: TENANT_ACTION_TYPES.ADD_UPDATE_TENANT_SUCCESS, payload: savedTenant });
      await refetch();
      openSnackbar({ open: true, message: 'Tenant created successfully', variant: 'alert', alert: { color: 'success' } });
      onClose();
      onSuccess?.(savedTenant, false);
    } catch (error) {
      openSnackbar({ open: true, message: error?.response?.data?.message || error?.message || 'Failed to create tenant.', variant: 'alert', alert: { color: 'error' } });
    } finally {
      setIsSaving(false);
    }
  };

  return (
    <Dialog open={open} onClose={handleClose} maxWidth="xs" fullWidth disableEscapeKeyDown={isSaving}>
      <DialogTitle>Add New Tenant</DialogTitle>
      <DialogContent>
        <Stack spacing={3} sx={{ mt: 1 }}>
          <Typography variant="body2" color="text.secondary">Enter the tenant's contact details. You can send a portal invite after adding the tenant.</Typography>
          <TextField fullWidth label="First Name *" value={tenantForm.firstname} onChange={(event) => setTenantForm({ ...tenantForm, firstname: event.target.value })} required />
          <TextField fullWidth label="Last Name *" value={tenantForm.lastname} onChange={(event) => setTenantForm({ ...tenantForm, lastname: event.target.value })} required />
          <TextField fullWidth label="Email" type="email" value={tenantForm.email} onChange={(event) => setTenantForm({ ...tenantForm, email: event.target.value })} />
          <TextField fullWidth label="Phone Number" value={tenantForm.phoneNumber} onChange={(event) => setTenantForm({ ...tenantForm, phoneNumber: event.target.value })} helperText="Provide an email address or phone number" />
        </Stack>
      </DialogContent>
      <DialogActions>
        <Button onClick={handleClose} disabled={isSaving}>Cancel</Button>
        <Button variant="contained" onClick={handleSubmit} disabled={isSaving} startIcon={isSaving ? <CircularProgress size={16} /> : null}>{isSaving ? 'Adding...' : 'Add Tenant'}</Button>
      </DialogActions>
    </Dialog>
  );
}
