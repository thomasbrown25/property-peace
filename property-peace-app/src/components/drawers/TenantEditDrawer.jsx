import ThemeAdaptiveDrawer from 'components/drawers/shared/ThemeAdaptiveDrawer';
import PropTypes from 'prop-types';
import { useEffect, useState } from 'react';

// material-ui
import { Box, Button, Divider, Stack, Typography, TextField, CircularProgress, IconButton, alpha, useTheme } from '@mui/material';
import CloseOutlined from '@ant-design/icons/CloseOutlined';
import { LocalizationProvider } from '@mui/x-date-pickers';
import { AdapterDateFns } from '@mui/x-date-pickers/AdapterDateFns';

// form
import * as Yup from 'yup';
import { useFormik, Form, FormikProvider } from 'formik';

// app
import { useDrawer } from 'contexts/DrawerContext';
import CircularWithPath from 'components/@extended/progress/CircularWithPath';
import FormInput from 'components/input/FormInput';
import { openSnackbar } from 'api/snackbar';

// hooks
import { useDispatch } from 'react-redux';
import useAuth from 'hooks/useAuth';
import useFetchTenants from 'hooks/useFetchTenants';
import { useSWRConfig } from 'swr';
import { dashboardEndpoints } from 'api/dashbord';

// api
import { addOrUpdateTenant } from 'store/tenant/tenant.action';

// ---------- validation ----------
const tenantSchema = Yup.object().shape({
  firstname: Yup.string().required('First name is required'),
  lastname: Yup.string().required('Last name is required'),
  email: Yup.string().email('Invalid email').nullable(),
  phoneNumber: Yup.string().nullable()
});

const buildInitialValues = (tenant) => {
  if (!tenant) {
    return {
      firstname: '',
      lastname: '',
      email: '',
      phoneNumber: ''
    };
  }
  return {
    id: tenant.id,
    firstname: tenant.firstname || '',
    lastname: tenant.lastname || '',
    email: tenant.email || '',
    phoneNumber: tenant.phoneNumber || ''
  };
};

export default function TenantEditDrawer({ tenant, open, onClose, onUpdateSuccess }) {
  const drawer = useDrawer();
  const dispatch = useDispatch();
  const theme = useTheme();
  const isDarkMode = theme.palette.mode === 'dark';
  const drawerBorder = isDarkMode ? alpha(theme.palette.primary.main, 0.18) : theme.palette.divider;
  const drawerSurface = isDarkMode ? theme.palette.background.default : '#ffffff';
  const drawerHeaderSurface = isDarkMode ? alpha(theme.palette.background.paper, 0.88) : '#ffffff';
  const drawerFooterSurface = isDarkMode ? alpha(theme.palette.background.paper, 0.94) : theme.palette.background.paper;
  const { user } = useAuth();
  const { mutate } = useSWRConfig();
  const { refetch: refetchTenants } = useFetchTenants();

  // Use drawer context if available, otherwise use props
  const isOpen = open !== undefined ? open : drawer.isOpenTenantEdit;
  const selectedTenant = tenant || drawer.selectedTenant;
  const handleClose = onClose || drawer.closeTenantEditDrawer;

  const [loading, setLoading] = useState(true);
  const hasAccount = !!(selectedTenant?.userId || selectedTenant?.UserId);

  useEffect(() => {
    setLoading(false);
  }, []);

  const formik = useFormik({
    initialValues: buildInitialValues(selectedTenant),
    validationSchema: tenantSchema,
    enableReinitialize: true,
    validateOnChange: true,
    validateOnBlur: true,
    onSubmit: async (values, { setSubmitting, resetForm }) => {
      try {
        if (!selectedTenant) {
          openSnackbar({
            open: true,
            message: 'No tenant selected for editing.',
            variant: 'alert',
            alert: { color: 'error' }
          });
          return;
        }

        const payload = {
          id: selectedTenant.id,
          leaseId: selectedTenant.leaseId || null,
          unitId: selectedTenant.unitId || null,
          propertyId: selectedTenant.propertyId || null,
          firstname: values.firstname,
          lastname: values.lastname,
          email: values.email || null,
          phoneNumber: values.phoneNumber || null
        };

        await dispatch(addOrUpdateTenant(payload));

        // Refetch tenants and dashboard data to ensure UI is updated
        await Promise.all([
          refetchTenants(),
          mutate(dashboardEndpoints.summary(user.id))
        ]);

        openSnackbar({
          open: true,
          message: 'Tenant updated successfully.',
          variant: 'alert',
          alert: { color: 'success' }
        });

        resetForm();
        if (onUpdateSuccess) {
          await onUpdateSuccess();
        }
        handleClose();
      } catch (error) {
        console.error(error);
        openSnackbar({
          open: true,
          message: error?.response?.data?.message || 'Failed to update tenant.',
          variant: 'alert',
          alert: { color: 'error' }
        });
      } finally {
        setSubmitting(false);
      }
    }
  });

  const { values, errors, touched, handleSubmit, isSubmitting, setFieldValue } = formik;

  if (loading) {
    return (
      <Box sx={{ p: 5 }}>
        <Stack direction="row" sx={{ justifyContent: 'center' }}>
          <CircularWithPath />
        </Stack>
      </Box>
    );
  }

  if (!selectedTenant) {
    return null;
  }

  return (
    <ThemeAdaptiveDrawer
      anchor="right"
      open={isOpen}
      onClose={handleClose}
      PaperProps={{
        sx: {
          width: { xs: '100%', sm: 520 },
          maxWidth: '100%',
          bgcolor: drawerSurface,
          backgroundImage: isDarkMode ? `linear-gradient(180deg, ${alpha(theme.palette.primary.main, 0.08)} 0%, transparent 180px)` : 'none',
          color: 'text.primary',
          borderLeft: `1px solid ${drawerBorder}`,
          boxShadow: isDarkMode ? `-18px 0 44px ${alpha('#020617', 0.45)}` : undefined
        }
      }}
    >
      <FormikProvider value={formik}>
        <LocalizationProvider dateAdapter={AdapterDateFns}>
          <Form noValidate autoComplete="off" onSubmit={handleSubmit} style={{ height: '100%', display: 'flex', flexDirection: 'column' }}>
            <Box sx={{ px: 3, py: 2, borderBottom: `1px solid ${drawerBorder}`, bgcolor: drawerHeaderSurface }}>
              <Stack direction="row" alignItems="center" justifyContent="space-between" spacing={2}>
                <Typography variant="h5" fontWeight={700}>Edit Tenant</Typography>
                <IconButton size="small" onClick={handleClose} disabled={isSubmitting}>
                  <CloseOutlined />
                </IconButton>
              </Stack>
            </Box>
            <Box sx={{ flex: 1, overflowY: 'auto', px: 3, py: 2.5 }}>
              <Stack spacing={3}>
                <Typography variant="body2" color="text.secondary">
                      Update the tenant's contact and lease information. Portal invitations are managed from the tenant list.
                </Typography>

                {/* Show account status if tenant already has account */}
                {hasAccount && (
                  <Box>
                    <Typography variant="subtitle2" sx={{ mb: 1.5, fontWeight: 600 }}>
                      Account Status
                    </Typography>
                    <Typography variant="body2" color="success.main">
                      ✓ Tenant has an active account
                    </Typography>
                  </Box>
                )}

                <Divider sx={{ borderColor: drawerBorder }} />

                <TextField
                  fullWidth
                  label="First Name *"
                  name="firstname"
                  value={values.firstname}
                  onChange={(e) => setFieldValue('firstname', e.target.value)}
                  error={touched.firstname && !!errors.firstname}
                  helperText={touched.firstname && errors.firstname}
                  required
                />
                <TextField
                  fullWidth
                  label="Last Name *"
                  name="lastname"
                  value={values.lastname}
                  onChange={(e) => setFieldValue('lastname', e.target.value)}
                  error={touched.lastname && !!errors.lastname}
                  helperText={touched.lastname && errors.lastname}
                  required
                />
                <TextField
                  fullWidth
                  label="Email"
                  type="email"
                  name="email"
                  value={values.email || ''}
                  onChange={(e) => setFieldValue('email', e.target.value)}
                  error={touched.email && !!errors.email}
                  helperText={touched.email ? errors.email : 'Optional'}
                  required={false}
                  disabled={hasAccount}
                />
                <FormInput
                  fullWidth
                  label="Phone Number"
                  name="phoneNumber"
                  value={values.phoneNumber || ''}
                  setFieldValue={setFieldValue}
                  touched={Boolean(touched.phoneNumber)}
                  errorText={errors.phoneNumber}
                  valueType="phone"
                />
              </Stack>
            </Box>
            <Box sx={{ px: 3, py: 2, borderTop: `1px solid ${drawerBorder}`, bgcolor: drawerFooterSurface, boxShadow: isDarkMode ? `0 -12px 28px ${alpha('#020617', 0.22)}` : 'none' }}>
              <Stack direction="row" justifyContent="flex-end" spacing={1}>
                <Button 
                  onClick={handleClose}
                  disabled={isSubmitting}
                >
                  Cancel
                </Button>
                <Button
                  variant="contained"
                  type="submit"
                  disabled={isSubmitting}
                  startIcon={isSubmitting ? <CircularProgress size={16} /> : null}
                >
                  {isSubmitting ? 'Saving...' : 'Save tenant'}
                </Button>
              </Stack>
            </Box>
          </Form>
        </LocalizationProvider>
      </FormikProvider>
    </ThemeAdaptiveDrawer>
  );
}

TenantEditDrawer.propTypes = {
  tenant: PropTypes.any,
  open: PropTypes.bool.isRequired,
  onClose: PropTypes.func.isRequired,
  onUpdateSuccess: PropTypes.func
};

