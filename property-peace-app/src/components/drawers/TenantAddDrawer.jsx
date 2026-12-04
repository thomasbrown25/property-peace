import ThemeAdaptiveDrawer from 'components/drawers/shared/ThemeAdaptiveDrawer';
import PropTypes from 'prop-types';
import { useEffect, useState, useRef, useMemo } from 'react';

// material-ui
import { 
  Box, 
  Button, 
  Divider, 
  Grid, 
  IconButton, 
  Stack, 
  Toolbar, 
  Typography, 
  Chip,
  FormControl,
  TextField,
  alpha,
  MenuItem,
  Select,
  useTheme
} from '@mui/material';
import CloseOutlined from '@ant-design/icons/CloseOutlined';
import DeleteOutlined from '@ant-design/icons/DeleteOutlined';
import PlusOutlined from '@ant-design/icons/PlusOutlined';
import CheckOutlined from '@ant-design/icons/CheckOutlined';
import { UserOutlined } from '@ant-design/icons';
import { LocalizationProvider } from '@mui/x-date-pickers';
import { AdapterDateFns } from '@mui/x-date-pickers/AdapterDateFns';

// form
import * as Yup from 'yup';
import { useFormik, Form, FormikProvider, FieldArray } from 'formik';

// app
import { useDrawer } from 'contexts/DrawerContext';
import CircularWithPath from 'components/@extended/progress/CircularWithPath';
import FormInput from 'components/input/FormInput';
import Autocomplete from 'components/@extended/AutoComplete';
import { openSnackbar } from 'api/snackbar';

// hooks
import { useDispatch, useSelector } from 'react-redux';
import useAuth from 'hooks/useAuth';
import useFetchTenants from 'hooks/useFetchTenants';
import useFetchProperties from 'hooks/useFetchProperties';
import { useSWRConfig } from 'swr';
import { dashboardEndpoints } from 'api/dashbord';

// api
import { addOrUpdateTenant } from 'store/tenant/tenant.action';

// selectors
import { selectProperty } from 'store/property/property.selector';

// ---------- validation ----------
const TenantSchema = Yup.object().shape({
  tenants: Yup.array().of(
    Yup.object().shape({
      email: Yup.string().trim().email('Invalid email').nullable(),
      firstname: Yup.string().trim().required('First name is required'),
      lastname: Yup.string().trim().required('Last name is required'),
      propertyUnitId: Yup.string().nullable(),
      leaseId: Yup.string().nullable(),
      phoneNumber: Yup.string().nullable()
    }).test('at-least-one-contact', 'Provide an email address or phone number', (tenant, context) =>
      Boolean(tenant?.email?.trim() || tenant?.phoneNumber?.trim()) || context.createError({ path: `${context.path}.email` })
    )
  )
});

const buildInitialValues = () => ({
  tenants: [
    { firstname: '', lastname: '', email: '', propertyUnitId: null, leaseId: null, phoneNumber: '', tempId: Date.now() }
  ]
});

const getPropertyId = (property) => property?.id ?? property?.Id ?? null;
const getUnitId = (unit) => unit?.id ?? unit?.Id ?? null;
const availableLeasesForUnit = (unit) => {
  const leases = unit?.leases || unit?.Leases || [unit?.lease || unit?.Lease].filter(Boolean);
  return leases.filter(Boolean);
};
const getPropertyUnits = (property) => property?.units || property?.Units || [];

const isMultiUnitProperty = (property) => {
  const propertyType = String(property?.propertyType || property?.PropertyType || '').toLowerCase();
  return ['multiunit', 'multifamily', 'smallmultifamily', 'apartmentbuilding', 'other'].includes(propertyType)
    || getPropertyUnits(property).length > 1;
};

const getPropertyName = (property) => (
  property?.name || property?.Name || property?.streetAddress || property?.StreetAddress || 'Unnamed property'
);

const getUnitName = (unit) => unit?.name || unit?.Name || unit?.unitNumber || unit?.UnitNumber || `Unit ${unit?.id ?? unit?.Id}`;

const formatPropertyUnitLabel = (property, unit) => {
  const propertyName = getPropertyName(property);
  if (!unit || !isMultiUnitProperty(property)) return propertyName;
  const unitName = String(getUnitName(unit)).trim();
  return `${propertyName}, ${unitName.startsWith('#') ? unitName : `#${unitName}`}`;
};

export default function TenantAddDrawer() {
  const drawer = useDrawer();
  const dispatch = useDispatch();
  const { user } = useAuth();
  const { mutate } = useSWRConfig();
  const theme = useTheme();

  const selectedProperty = useSelector(selectProperty);
  const { properties = [] } = useFetchProperties();
  const { tenants = [], refetch: refetchTenants } = useFetchTenants();

  const propertyUnitOptions = useMemo(() => {
    const sourceProperties = [...properties];
    const selectedPropertyId = getPropertyId(selectedProperty);
    if (selectedPropertyId && !sourceProperties.some((property) => String(getPropertyId(property)) === String(selectedPropertyId))) {
      sourceProperties.unshift(selectedProperty);
    }

    return sourceProperties.flatMap((property) => {
      const propertyId = getPropertyId(property);
      const units = getPropertyUnits(property);
      if (isMultiUnitProperty(property)) {
        if (!units.length) {
          return [{ id: `${propertyId}-property`, property, unit: null, label: getPropertyName(property) }];
        }
        return units.map((unit) => ({
          id: `${propertyId}-${getUnitId(unit)}`,
          property,
          unit,
          label: formatPropertyUnitLabel(property, unit)
        }));
      }

      const unit = units[0] || null;
      return [{ id: `${propertyId}-${getUnitId(unit) ?? 'property'}`, property, unit, label: getPropertyName(property) }];
    });
  }, [properties, selectedProperty]);

  const [loading, setLoading] = useState(true);
  const [initialValues] = useState(buildInitialValues);
  const savedTenantRowsRef = useRef(new Set());

  useEffect(() => setLoading(false), []);

  const formik = useFormik({
    initialValues,
    validationSchema: TenantSchema,
    onSubmit: async (values, { setSubmitting, resetForm }) => {
      try {
        for (const t of values.tenants) {
          const tenantKey = t.tempId;
          if (savedTenantRowsRef.current.has(tenantKey)) continue;
          const chosenOption = propertyUnitOptions.find((option) => option.id === t.propertyUnitId);
          const leases = availableLeasesForUnit(chosenOption?.unit);
          const selectedLease = leases.find((lease) => String(lease.id ?? lease.Id) === String(t.leaseId)) || (leases.length === 1 ? leases[0] : null);
          const tenantPayload = {
            PropertyId: getPropertyId(chosenOption?.property),
            UnitId: getUnitId(chosenOption?.unit),
            LeaseId: selectedLease?.id ?? selectedLease?.Id ?? null,
            Firstname: t.firstname.trim(),
            Lastname: t.lastname.trim(),
            Email: t.email?.trim() || null,
            PhoneNumber: t.phoneNumber?.trim() || null
          };
          if (leases.length > 1 && !selectedLease) {
            throw new Error('Select a lease for the chosen unit.');
          }
          await dispatch(addOrUpdateTenant(tenantPayload));
          savedTenantRowsRef.current.add(tenantKey);
        }

        await mutate(dashboardEndpoints.summary(user.id));
        await refetchTenants();

        openSnackbar({
          open: true,
          message: `${values.tenants.length} tenant(s) added successfully.`,
          variant: 'alert',
          alert: { color: 'success' }
        });

        savedTenantRowsRef.current.clear();
        resetForm();
        drawer.closeTenantAddDrawer();
      } catch (error) {
        console.error(error);
        openSnackbar({
          open: true,
          message: error?.response?.data?.message || error?.message || 'Failed to add tenant(s).',
          variant: 'alert',
          alert: { color: 'error' }
        });
      } finally {
        setSubmitting(false);
      }
    }
  });

  const { values, errors, touched, handleSubmit, isSubmitting, setFieldValue, submitCount } = formik;
  const isDark = theme.palette.mode === 'dark';
  const drawerAccent = theme.palette.primary.main;

  if (loading) {
    return (
      <Box sx={{ p: 5 }}>
        <Stack direction="row" sx={{ justifyContent: 'center' }}>
          <CircularWithPath />
        </Stack>
      </Box>
    );
  }

  return (
    <ThemeAdaptiveDrawer
      anchor="right"
      open={drawer.isOpenTenantAdd}
      onClose={drawer.closeTenantAddDrawer}
      PaperProps={{
        sx: {
          width: { xs: '100%', sm: 620, md: 680 },
          bgcolor: 'background.paper',
          backgroundImage: isDark
            ? `radial-gradient(circle at 18% 0%, ${alpha(drawerAccent, 0.16)} 0%, transparent 34%), linear-gradient(180deg, ${alpha('#0f1b2b', 0.98)} 0%, ${alpha('#101a2a', 1)} 100%)`
            : `linear-gradient(180deg, ${alpha(theme.palette.primary.lighter || drawerAccent, 0.34)} 0%, ${theme.palette.background.paper} 42%)`,
          borderLeft: `1px solid ${isDark ? alpha(drawerAccent, 0.28) : theme.palette.divider}`,
          boxShadow: isDark ? `-26px 0 70px ${alpha(theme.palette.common.black, 0.42)}` : `-18px 0 48px ${alpha(theme.palette.grey[500], 0.16)}`,
          display: 'flex',
          flexDirection: 'column'
        }
      }}
    >
      <FormikProvider value={formik}>
        <LocalizationProvider dateAdapter={AdapterDateFns}>
          <Form noValidate autoComplete="off" onSubmit={handleSubmit} style={{ display: 'contents' }}>
            {/* Header */}
            <Toolbar
              sx={{
                px: 3,
                minHeight: 68,
                borderBottom: `1px solid ${isDark ? alpha(theme.palette.common.white, 0.08) : theme.palette.divider}`,
                backgroundImage: isDark ? `linear-gradient(90deg, ${alpha(drawerAccent, 0.1)}, transparent 62%)` : 'none'
              }}
            >
              <Box sx={{ flexGrow: 1 }}>
                <Typography variant="h5" sx={{ fontWeight: 800, lineHeight: 1.15 }}>
                  Add Tenants
                </Typography>
              </Box>
              <IconButton
                onClick={drawer.closeTenantAddDrawer}
                size="large"
                sx={{
                  border: `1px solid ${isDark ? alpha(theme.palette.common.white, 0.1) : theme.palette.divider}`,
                  bgcolor: isDark ? alpha(theme.palette.common.white, 0.03) : alpha(theme.palette.grey[100], 0.7),
                  '&:hover': { bgcolor: alpha(drawerAccent, 0.12), borderColor: alpha(drawerAccent, 0.35) }
                }}
              >
                <CloseOutlined />
              </IconButton>
            </Toolbar>

            {/* Content */}
            <Box
              sx={{
                px: 3,
                py: 2.5,
                flex: 1,
                overflowY: 'auto',
                '&::-webkit-scrollbar': { width: 8 },
                '&::-webkit-scrollbar-thumb': {
                  borderRadius: 999,
                  bgcolor: isDark ? alpha(theme.palette.common.white, 0.12) : alpha(theme.palette.grey[500], 0.26)
                }
              }}
            >
              <Grid container spacing={3}>
                {/* Each tenant can optionally be associated with a property and unit. */}
                <FieldArray
                  name="tenants"
                  render={(arrayHelpers) => (
                    <Grid size={{ xs: 12 }}>
                      <Stack spacing={2}>
                        {values.tenants && values.tenants.length > 0 ? (
                          values.tenants.map((tenant, index) => {
                            const tenantErrors = errors.tenants?.[index];
                            const tenantTouched = touched.tenants?.[index];
                            const tenantId = tenant.tempId || tenant.id || `temp-${index}`;
                            const chosenOption = propertyUnitOptions.find((option) => option.id === tenant.propertyUnitId);
                            const existingTenants = chosenOption ? tenants.filter((existing) => (
                              String(existing.propertyId ?? existing.PropertyId ?? existing.unit?.propertyId ?? existing.Unit?.PropertyId) === String(getPropertyId(chosenOption.property))
                              && (!getUnitId(chosenOption.unit) || String(existing.unitId ?? existing.UnitId) === String(getUnitId(chosenOption.unit)))
                            )) : [];

                            return (
                              <Box key={tenantId} sx={{ pt: index ? 2 : 0, borderTop: index ? `1px solid ${theme.palette.divider}` : 'none' }}>
                                <Stack spacing={2}>
                                  {values.tenants.length > 1 && (
                                    <Stack direction="row" justifyContent="flex-end">
                                      <IconButton size="small" onClick={() => arrayHelpers.remove(index)} sx={{ color: 'error.main', border: `1px solid ${alpha(theme.palette.error.main, 0.28)}`, borderRadius: 1 }} title="Remove tenant">
                                        <DeleteOutlined style={{ fontSize: 14 }} />
                                      </IconButton>
                                    </Stack>
                                  )}
                                  <Grid container spacing={2}>
                                      {/* First and Last Name - always shown and required */}
                                      <Grid size={{ xs: 12, sm: 6 }}>
                                        <FormInput
                                          name={`tenants.${index}.firstname`}
                                          label="First Name"
                                          value={tenant.firstname}
                                          setFieldValue={setFieldValue}
                                          touched={submitCount > 0 && Boolean(tenantTouched?.firstname)}
                                          errorText={submitCount > 0 ? tenantErrors?.firstname : undefined}
                                        />
                                      </Grid>

                                      <Grid size={{ xs: 12, sm: 6 }}>
                                        <FormInput
                                          name={`tenants.${index}.lastname`}
                                          label="Last Name"
                                          value={tenant.lastname}
                                          setFieldValue={setFieldValue}
                                          touched={submitCount > 0 && Boolean(tenantTouched?.lastname)}
                                          errorText={submitCount > 0 ? tenantErrors?.lastname : undefined}
                                        />
                                      </Grid>

                                      {/* Email is optional when a phone number is provided */}
                                      <Grid size={12}>
                                        <FormInput
                                          name={`tenants.${index}.email`}
                                          label="Email"
                                          type="email"
                                          value={tenant.email}
                                          setFieldValue={setFieldValue}
                                          touched={(submitCount > 0 && Boolean(tenantTouched?.email)) || Boolean(tenantTouched?.email)}
                                          errorText={typeof tenantErrors?.email === 'string' ? tenantErrors.email : undefined}
                                        />
                                      </Grid>

                                      <Grid size={12}>
                                        <FormInput
                                          name={`tenants.${index}.phoneNumber`}
                                          label="Phone Number"
                                          value={tenant.phoneNumber}
                                          setFieldValue={setFieldValue}
                                          touched={submitCount > 0 && Boolean(tenantTouched?.phoneNumber)}
                                          errorText={submitCount > 0 ? tenantErrors?.phoneNumber : undefined}
                                        />
                                      </Grid>


                                      <Grid size={12}>
                                        <Stack spacing={0.75}>
                                          <Typography variant="caption" fontWeight={600} color="text.secondary">
                                            Property / Unit (optional)
                                          </Typography>
                                          <Autocomplete
                                            options={propertyUnitOptions}
                                            width="100%"
                                            value={propertyUnitOptions.find((option) => option.id === tenant.propertyUnitId) || null}
                                            onChange={(_, option) => {
                                              const leases = availableLeasesForUnit(option?.unit);
                                              setFieldValue(`tenants.${index}.propertyUnitId`, option?.id ?? null);
                                              setFieldValue(`tenants.${index}.leaseId`, leases.length === 1 ? String(leases[0].id ?? leases[0].Id) : null);
                                            }}
                                            isOptionEqualToValue={(option, value) => option.id === value.id}
                                            getOptionLabel={(option) => option?.label ?? ''}
                                            filterOptions={(options, state) => {
                                              const query = state.inputValue.trim().toLowerCase();
                                              if (!query) return options;
                                              return options.filter((option) => option.label.toLowerCase().includes(query));
                                            }}
                                            renderOption={(props, option) => (
                                              <Box component="li" {...props} key={option.id}>
                                                <Typography variant="body2" fontWeight={600}>{option.label}</Typography>
                                              </Box>
                                            )}
                                            renderInput={(params) => <TextField {...params} placeholder="Search property or unit" fullWidth />}
                                            disablePortal={false}
                                            sx={{
                                              '& .MuiOutlinedInput-root': {
                                                minHeight: 34,
                                                borderRadius: 1,
                                                bgcolor: 'background.paper',
                                                py: 0.25,
                                                '& fieldset': { borderColor: alpha(theme.palette.grey[500], 0.24) },
                                                '&:hover fieldset': { borderColor: alpha(theme.palette.primary.main, 0.45) },
                                                '&.Mui-focused fieldset': { borderColor: theme.palette.primary.main, borderWidth: 1 }
                                              },
                                              '& .MuiInputBase-input': { fontSize: '0.875rem' }
                                            }}
                                          />
                                          {availableLeasesForUnit(chosenOption?.unit).length > 1 && (
                                            <FormControl fullWidth>
                                              <Typography variant="caption" fontWeight={600} color="text.secondary">Lease</Typography>
                                              <Select
                                                value={tenant.leaseId || ''}
                                                onChange={(event) => setFieldValue(`tenants.${index}.leaseId`, event.target.value || null)}
                                                displayEmpty
                                                inputProps={{ 'aria-label': 'Lease' }}
                                              >
                                                <MenuItem value="" disabled>Select a lease</MenuItem>
                                                {availableLeasesForUnit(chosenOption?.unit).map((lease) => (
                                                  <MenuItem key={lease.id ?? lease.Id} value={String(lease.id ?? lease.Id)}>{lease.name || lease.Name || `Lease ${lease.id ?? lease.Id}`}</MenuItem>
                                                ))}
                                              </Select>
                                            </FormControl>
                                          )}
                                          {existingTenants.length > 0 && (
                                            <Stack direction="row" spacing={1} flexWrap="wrap" useFlexGap>
                                              <Typography variant="caption" color="text.secondary">Existing tenants:</Typography>
                                              {existingTenants.map((existing) => (
                                                <Chip
                                                  key={existing.id ?? existing.Id}
                                                  size="small"
                                                  variant="outlined"
                                                  label={`${existing.firstname ?? existing.Firstname ?? ''} ${existing.lastname ?? existing.Lastname ?? ''}`.trim() || existing.email || 'Unnamed tenant'}
                                                />
                                              ))}
                                            </Stack>
                                          )}
                                        </Stack>
                                      </Grid>

                                    </Grid>

                                  {/* Display validation errors after a submit attempt */}
                                    {submitCount > 0 && tenantErrors && Object.keys(tenantErrors).length > 0 && (
                                      <Box sx={{ mt: 2, pt: 2, borderTop: (theme) => `1px solid ${alpha(theme.palette.error.main, 0.2)}` }}>
                                        <Typography variant="caption" color="error" sx={{ fontWeight: 600, mb: 1, display: 'block' }}>
                                          Please fix the following errors:
                                        </Typography>
                                        <Stack spacing={0.5}>
                                          {Object.entries(tenantErrors).map(([field, error]) => {
                                            if (typeof error === 'string') {
                                              return (
                                                <Typography key={field} variant="caption" color="error" sx={{ display: 'block' }}>
                                                  • {error}
                                                </Typography>
                                              );
                                            }
                                            return null;
                                          })}
                                        </Stack>
                                      </Box>
                                    )}
                                </Stack>
                              </Box>
                            );
                          })
                        ) : (
                          <Box
                            sx={{
                              p: 3,
                              textAlign: 'center',
                              bgcolor: (theme) => alpha(theme.palette.background.paper, 0.5),
                              borderRadius: 1,
                              border: (theme) => `1px dashed ${theme.palette.divider}`
                            }}
                          >
                            <UserOutlined style={{ fontSize: 32, color: theme.palette.text.disabled, marginBottom: 8 }} />
                            <Typography variant="body2" color="text.secondary" sx={{ mb: 2 }}>
                              No tenants added yet.
                            </Typography>
                            <Button
                              variant="outlined"
                              size="small"
                              startIcon={<PlusOutlined />}
                              onClick={() =>
                                arrayHelpers.push({
                                  firstname: '',
                                  lastname: '',
                                  email: '',
                                  phoneNumber: '',
                                  propertyUnitId: null,
                                  leaseId: null,
                                  tempId: Date.now()
                                })
                              }
                            >
                              Add Tenant
                            </Button>
                          </Box>
                        )}
                        {values.tenants && values.tenants.length > 0 && (
                          <Button
                            startIcon={<PlusOutlined />}
                            variant="outlined"
                            onClick={() => arrayHelpers.push({ firstname: '', lastname: '', email: '', propertyUnitId: null, leaseId: null, phoneNumber: '', tempId: Date.now() })}
                            sx={{
                              py: 1.15,
                              borderRadius: 1,
                              fontWeight: 700,
                              bgcolor: 'transparent',
                              borderColor: isDark ? alpha(theme.palette.common.white, 0.28) : theme.palette.divider,
                              '&:hover': {
                                bgcolor: alpha(drawerAccent, isDark ? 0.1 : 0.05),
                                borderColor: alpha(drawerAccent, 0.62)
                              }
                            }}
                          >
                            Add Another Tenant
                          </Button>
                        )}
                      </Stack>
                    </Grid>
                  )}
                />
              </Grid>
            </Box>

            <Divider sx={{ borderColor: isDark ? alpha(theme.palette.common.white, 0.08) : theme.palette.divider }} />

            {/* Footer */}
            <Stack
              direction="row"
              spacing={1.5}
              sx={{
                p: 2.5,
                justifyContent: 'flex-end',
                bgcolor: isDark ? alpha(theme.palette.common.black, 0.12) : alpha(theme.palette.background.paper, 0.86),
                backdropFilter: 'blur(10px)'
              }}
            >
              <Button
                variant="text"
                onClick={drawer.closeTenantAddDrawer}
                startIcon={<CloseOutlined style={{ fontSize: 16, color: 'inherit' }} />}
                sx={{
                  color: 'text.secondary',
                  textTransform: 'none',
                  borderRadius: 1.5,
                  px: 1.5,
                  '&:hover': {
                    bgcolor: isDark ? alpha(theme.palette.common.white, 0.06) : alpha(theme.palette.common.black, 0.04)
                  }
                }}
              >
                Cancel
              </Button>
              <Button
                type="submit"
                    variant="contained"
                    disabled={isSubmitting || values.tenants.length === 0}
                    startIcon={<CheckOutlined style={{ fontSize: 16, color: 'inherit' }} />}
                    sx={{
                      color: '#fff',
                      textTransform: 'none',
                      borderRadius: 1.75,
                      px: 2,
                      minHeight: 40,
                      fontWeight: 800,
                      boxShadow: isDark ? `0 12px 30px ${alpha(drawerAccent, 0.32)}` : `0 10px 22px ${alpha(drawerAccent, 0.22)}`,
                      '&:hover': {
                        boxShadow: isDark ? `0 14px 34px ${alpha(drawerAccent, 0.4)}` : `0 12px 26px ${alpha(drawerAccent, 0.28)}`
                      },
                      '&:disabled': {
                        color: 'text.disabled',
                        bgcolor: isDark ? alpha(theme.palette.common.white, 0.08) : alpha(theme.palette.action.disabled, 0.12),
                        boxShadow: 'none'
                      }
                    }}
                  >
                    Save Tenants
              </Button>
            </Stack>
          </Form>
        </LocalizationProvider>
      </FormikProvider>
    </ThemeAdaptiveDrawer>
  );
}

TenantAddDrawer.propTypes = {
  property: PropTypes.any
};
