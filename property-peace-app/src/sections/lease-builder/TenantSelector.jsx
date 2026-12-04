import { useMemo, useState } from 'react';
import PropTypes from 'prop-types';

// material-ui
import {
  Box,
  Typography,
  Grid,
  FormControl,
  InputLabel,
  Select,
  MenuItem,
  Chip,
  Card,
  CardContent,
  Checkbox,
  ListItemText,
  CircularProgress,
  Alert,
  Button,
  Dialog,
  DialogTitle,
  DialogContent,
  DialogActions,
  TextField,
  Stack
} from '@mui/material';
import { UserAddOutlined } from '@ant-design/icons';

// project imports
import { useSelector, useDispatch } from 'react-redux';
import { selectTenants } from 'store/tenant/tenant.selector';
import { TENANT_ACTION_TYPES } from 'store/tenant/tenant.types';
import { getAllTenants } from 'store/tenant/tenant.action';
import useFetchAllTenants from 'hooks/useFetchAllTenants';
import { openSnackbar } from 'api/snackbar';
import axiosServices from 'utils/axios';
import { setupId } from './leaseSetup.mjs';

// ==============================|| TENANT SELECTOR ||============================== //

export default function TenantSelector({
  selectedTenants,
  onSelectTenants,
  propertyId,
  unitId
}) {
  const dispatch = useDispatch();
  const { isLoading } = useFetchAllTenants(); // Ensure tenants are loaded and get loading state
  const allTenants = useSelector(selectTenants);
  const [error, setError] = useState(null);
  const [inviteDialogOpen, setInviteDialogOpen] = useState(false);
  const [inviting, setInviting] = useState(false);
  const [inviteForm, setInviteForm] = useState({
    firstname: '',
    lastname: '',
    email: '',
    phoneNumber: ''
  });

  const availableTenants = useMemo(() => {
    // Tenants can be included in more than one lease. Keep selected tenants visible
    // while the organization list refreshes, without duplicating them in the picker.
    const tenantsById = new Map();
    for (const tenant of [...(allTenants || []), ...selectedTenants]) {
      const id = setupId(tenant);
      if (id && !tenantsById.has(id)) tenantsById.set(id, tenant);
    }
    return [...tenantsById.values()];
  }, [allTenants, selectedTenants]);
  const selectedTenantIds = selectedTenants.map(setupId);

  const handleTenantChange = (event) => {
    const value = event.target.value;
    const selected = availableTenants.filter((tenant) => value.includes(setupId(tenant)));
    onSelectTenants(selected);
  };

  const handleCreateTenant = async () => {
    // Validate form
    if (!inviteForm.firstname || !inviteForm.lastname) {
      openSnackbar('error', 'Please fill in First name and Last name');
      return;
    }

    if (!inviteForm.email?.trim() && !inviteForm.phoneNumber?.trim()) {
      openSnackbar('error', 'Enter an email address or phone number');
      return;
    }

    // Validate email format if provided
    if (inviteForm.email && !inviteForm.email.match(/^[^\s@]+@[^\s@]+\.[^\s@]+$/)) {
      openSnackbar('error', 'Please enter a valid email address');
      return;
    }

    // Check if tenant with this email already exists (if email provided)
    if (inviteForm.email) {
      const emailToCheck = inviteForm.email.trim().toLowerCase();
      const existingTenant = allTenants?.find(
        t => t.email && t.email.toLowerCase() === emailToCheck
      );

      if (existingTenant) {
        // Tenant already exists - add them to selected tenants if not already selected
        const isAlreadySelected = selectedTenantIds.includes(setupId(existingTenant));
        if (!isAlreadySelected) {
          const newSelectedTenants = [...selectedTenants, existingTenant];
          onSelectTenants(newSelectedTenants);
          openSnackbar('info', `Tenant with email ${inviteForm.email} already exists. Added to selection.`);
        } else {
          openSnackbar('info', `Tenant with email ${inviteForm.email} is already selected.`);
        }
        
        // Reset form and close dialog
        setInviteForm({
          firstname: '',
          lastname: '',
          email: '',
          phoneNumber: ''
        });
        setInviteDialogOpen(false);
        return;
      }
    }

    setInviting(true);
    try {
      // Create tenant payload
      const tenantPayload = {
        PropertyId: propertyId || null,
        UnitId: unitId || null,
        LeaseId: null,
        Firstname: inviteForm.firstname.trim(),
        Lastname: inviteForm.lastname.trim(),
        Email: inviteForm.email?.trim() || null,
        PhoneNumber: inviteForm.phoneNumber?.trim() || null
      };

      // Save tenant first
      const saveResponse = await axiosServices.post('/api/tenant', tenantPayload);
      const tenantId = saveResponse.data?.data?.Id || saveResponse.data?.data?.id;
      const savedTenant = saveResponse.data?.data;

      if (!tenantId) {
        openSnackbar('error', 'Failed to create tenant.');
        setInviting(false);
        return;
      }

      // Update Redux store with the saved tenant
      if (savedTenant) {
        dispatch({
          type: TENANT_ACTION_TYPES.ADD_UPDATE_TENANT_SUCCESS,
          payload: savedTenant
        });
      }

      // Refresh tenant list to include the new tenant
      await dispatch(getAllTenants());

      // Ensure the saved tenant has the correct structure for selection
      const tenantToAdd = {
        id: savedTenant.id || savedTenant.Id || tenantId,
        firstname: savedTenant.firstname || savedTenant.Firstname || inviteForm.firstname.trim(),
        lastname: savedTenant.lastname || savedTenant.Lastname || inviteForm.lastname.trim(),
        email: savedTenant.email || savedTenant.Email || inviteForm.email?.trim() || null,
        phoneNumber: savedTenant.phoneNumber || savedTenant.PhoneNumber || inviteForm.phoneNumber?.trim() || null,
        propertyId: savedTenant.propertyId || savedTenant.PropertyId || propertyId || null,
        unitId: savedTenant.unitId || savedTenant.UnitId || unitId || null
      };

      // Add tenant to selected tenants - this will make it show as selected
      const isAlreadySelected = selectedTenantIds.includes(setupId(tenantToAdd));
      if (!isAlreadySelected) {
        const newSelectedTenants = [...selectedTenants, tenantToAdd];
        onSelectTenants(newSelectedTenants);
      }

      openSnackbar('success', 'Tenant created successfully');
      
      // Reset form and close dialog
      setInviteForm({
        firstname: '',
        lastname: '',
        email: '',
        phoneNumber: ''
      });
      setInviteDialogOpen(false);
    } catch (error) {
      console.error('Error creating tenant:', error);
      openSnackbar('error', error?.response?.data?.message || 'Failed to create tenant');
    } finally {
      setInviting(false);
    }
  };

  // Use the loading state from the hook, not based on tenant count
  if (isLoading) {
    return (
      <Box display="flex" justifyContent="center" alignItems="center" minHeight="300px">
        <CircularProgress />
      </Box>
    );
  }

  if (error) {
    return <Alert severity="error">{error}</Alert>;
  }

  // Removed property/unit requirement - we show all organization tenants

  return (
    <Box>
      <Typography variant="h5" sx={{ mb: 3 }}>
        Select Tenants (Optional)
      </Typography>
      <Typography variant="body2" color="text.secondary" sx={{ mb: 3 }}>
        Select one or more tenants for this lease. Tenants with existing leases can also be selected. You can add tenants later.
      </Typography>

      <Grid container spacing={3}>
        <Grid size={{ xs: 12 }}>
          <Stack direction="row" spacing={2} alignItems="center" sx={{ mb: 2 }}>
            <FormControl fullWidth>
              <InputLabel>Select Tenants</InputLabel>
              <Select
                multiple
                value={selectedTenantIds}
                label="Select Tenants"
                onChange={handleTenantChange}
                renderValue={(selected) => (
                  <Box sx={{ display: 'flex', flexWrap: 'wrap', gap: 0.5 }}>
                    {selected.map((id) => {
                      const tenant = availableTenants.find((tenant) => setupId(tenant) === id);
                      return tenant ? (
                        <Chip key={id} label={`${tenant.firstname || tenant.Firstname || ''} ${tenant.lastname || tenant.Lastname || ''}`} size="small" />
                      ) : null;
                    })}
                  </Box>
                )}
              >
                {availableTenants.length === 0 ? (
                  <MenuItem disabled>No tenants available in your organization</MenuItem>
                ) : (
                  availableTenants.map((tenant) => (
                    <MenuItem key={setupId(tenant)} value={setupId(tenant)}>
                      <Checkbox checked={selectedTenantIds.includes(setupId(tenant))} />
                      <ListItemText
                        primary={`${tenant.firstname || tenant.Firstname || ''} ${tenant.lastname || tenant.Lastname || ''}`}
                        secondary={tenant.email || tenant.Email || tenant.phoneNumber || tenant.PhoneNumber}
                      />
                    </MenuItem>
                  ))
                )}
              </Select>
            </FormControl>
            <Button
              variant="outlined"
              startIcon={<UserAddOutlined />}
              onClick={() => setInviteDialogOpen(true)}
              sx={{ minWidth: 'auto', whiteSpace: 'nowrap' }}
            >
              Add Tenant
            </Button>
          </Stack>
        </Grid>

        {selectedTenants.length > 0 && (
          <Grid size={{ xs: 12 }}>
            <Card variant="outlined">
              <CardContent>
                <Typography variant="subtitle1" sx={{ mb: 1, fontWeight: 600 }}>
                  Selected Tenants ({selectedTenants.length})
                </Typography>
                {selectedTenants.map((tenant) => (
                  <Typography key={setupId(tenant)} variant="body2" color="text.secondary" sx={{ mb: 0.5 }}>
                    • {tenant.firstname} {tenant.lastname}
                    {tenant.email && ` (${tenant.email})`}
                  </Typography>
                ))}
              </CardContent>
            </Card>
          </Grid>
        )}
      </Grid>

      {/* Add Tenant Dialog */}
      <Dialog open={inviteDialogOpen} onClose={() => !inviting && setInviteDialogOpen(false)} maxWidth="sm" fullWidth>
        <DialogTitle>Add New Tenant</DialogTitle>
        <DialogContent>
          <Stack spacing={3} sx={{ mt: 1 }}>
            <Typography variant="body2" color="text.secondary">
              Enter the tenant's information. Portal access can be invited after the tenant is saved.
            </Typography>
            <TextField
              fullWidth
              label="First Name *"
              value={inviteForm.firstname}
              onChange={(e) => setInviteForm({ ...inviteForm, firstname: e.target.value })}
              required
            />
            <TextField
              fullWidth
              label="Last Name *"
              value={inviteForm.lastname}
              onChange={(e) => setInviteForm({ ...inviteForm, lastname: e.target.value })}
              required
            />
            <TextField
              fullWidth
              label="Email"
              type="email"
              value={inviteForm.email}
              onChange={(e) => setInviteForm({ ...inviteForm, email: e.target.value })}
              helperText="Optional when a phone number is provided"
            />
            <TextField
              fullWidth
              label="Phone Number"
              value={inviteForm.phoneNumber}
              onChange={(e) => setInviteForm({ ...inviteForm, phoneNumber: e.target.value })}
            />
          </Stack>
        </DialogContent>
        <DialogActions>
          <Button onClick={() => setInviteDialogOpen(false)} disabled={inviting}>
            Cancel
          </Button>
          <Button
            variant="contained"
            onClick={handleCreateTenant}
            disabled={inviting || !inviteForm.firstname || !inviteForm.lastname || (!inviteForm.email?.trim() && !inviteForm.phoneNumber?.trim())}
            startIcon={inviting ? <CircularProgress size={16} /> : null}
          >
            {inviting ? 'Creating...' : 'Create Tenant'}
          </Button>
        </DialogActions>
      </Dialog>
    </Box>
  );
}

TenantSelector.propTypes = {
  selectedTenants: PropTypes.array.isRequired,
  onSelectTenants: PropTypes.func.isRequired,
  propertyId: PropTypes.number,
  unitId: PropTypes.number
};
