import { isDetachedSingleUnitType } from 'utils/propertyType';
import { useEffect, useMemo, useState, useRef, useCallback, memo } from 'react';
import { useParams, useNavigate } from 'react-router-dom';
import { useDispatch, useSelector } from 'react-redux';

// material-ui
import {
  Box,
  Typography,
  Stack,
  Divider,
  Grid,
  Paper,
  Button,
  Card,
  CardContent,
  IconButton,
  alpha,
  CircularProgress,
  InputAdornment,
  Chip,
  Dialog,
  DialogTitle,
  DialogContent,
  DialogActions,
  TextField,
  List,
  ListItem,
  ListItemButton,
  ListItemText,
  ListItemAvatar,
  Avatar,
  useTheme
} from '@mui/material';
import {
  ArrowLeftOutlined,
  UserOutlined,
  PlusOutlined,
  EditOutlined,
  DeleteOutlined,
  SendOutlined,
  ReloadOutlined,
  MailOutlined,
  PhoneOutlined,
  CheckOutlined,
  CloseOutlined,
  HomeOutlined,
  FileTextOutlined,
  UserAddOutlined,
  SearchOutlined
} from '@ant-design/icons';

// form
import * as Yup from 'yup';
import { useFormik, Form, FormikProvider, FieldArray } from 'formik';
import { LocalizationProvider } from '@mui/x-date-pickers';
import { AdapterDateFns } from '@mui/x-date-pickers/AdapterDateFns';

// project imports
import FormInput from 'components/input/FormInput';
import FormSelect from 'components/input/FormSelect';
import Autocomplete from 'components/@extended/AutoComplete';
import { openSnackbar } from 'api/snackbar';
import { formatCurrency, formatPhone, formatPhoneInput } from 'utils/formatters';
import { useDrawer } from 'contexts/DrawerContext';
import TenantEditDrawer from 'components/drawers/TenantEditDrawer';
import AddTenantDialog from 'components/dialogs/AddTenantDialog';
import { tenantInviteAPI } from 'api';
import axiosServices from 'utils/axios';
import { getActiveOrganizationId } from 'utils/impersonationSession';
import ConfirmationDialog from 'components/dialogs/ConfirmationDialog';

// hooks
import useAuth from 'hooks/useAuth';
import useFetchProperties from 'hooks/useFetchProperties';
import useIsSingleUnitProfile from 'hooks/useIsSingleUnitProfile';
import useFetchAllTenants from 'hooks/useFetchAllTenants';

// selectors
import { selectProperties, selectProperty } from 'store/property/property.selector';
import { selectLease } from 'store/lease/lease.selector';
import { selectTenants } from 'store/tenant/tenant.selector';

// actions
import { addOrUpdateLease, setLease } from 'store/lease/lease.action';
import { setProperty } from 'store/property/property.action';
import { setUnit } from 'store/unit/unit.action';
import { addOrUpdateTenant, deleteTenant } from 'store/tenant/tenant.action';

// options
import { leaseLengthOptions, rentDueDayOptions, rentFrequencyOptions } from 'utils/models';
import { useSWRConfig } from 'swr';
import { dashboardEndpoints } from 'api/dashbord';

// ---------- helpers ----------
const pad = (n) => String(n).padStart(2, '0');
const toInputDate = (d) => (d instanceof Date ? `${d.getFullYear()}-${pad(d.getMonth() + 1)}-${pad(d.getDate())}` : '');

function addMonths(date, months) {
  const d = new Date(date.getTime());
  const day = d.getDate();
  d.setMonth(d.getMonth() + Number(months));
  if (d.getDate() !== day) d.setDate(0);
  return d;
}

// ---------- validation ----------
const LeaseSchema = Yup.object().shape({
  propertyId: Yup.mixed().required('Property is required'),
  unitId: Yup.mixed().nullable(),
  leaseStartDate: Yup.string().required('Lease start date is required'),
  leaseEndDate: Yup.string().required('Lease end date is required'),
  rentFrequency: Yup.string().oneOf(['monthly', 'quarterly', 'yearly']).required(),
  rentDueDay: Yup.number().min(1).max(31).required('Rent due day is required'),
  leaseLength: Yup.number().min(0).required('Lease length is required'),
  rentAmount: Yup.number().typeError('Enter a valid amount').min(0).required('Rent amount is required'),
  tenants: Yup.array().of(
    Yup.object().shape({
      id: Yup.number().nullable(),
      userId: Yup.number().nullable(),
      firstname: Yup.string().required('First name is required'),
      lastname: Yup.string().required('Last name is required'),
      email: Yup.string().email('Invalid email').nullable(),
      phoneNumber: Yup.string().nullable()
    }).test(
      'tenant-contact',
      'At least an email address or phone number is required',
      (tenant) => Boolean(tenant?.id || tenant?.email?.trim() || tenant?.phoneNumber?.trim())
    )
  )
});

export default function LeaseEditPage() {
  const { leaseId } = useParams();
  const navigate = useNavigate();
  const dispatch = useDispatch();
  const drawer = useDrawer();
  const { user } = useAuth();
  const { mutate } = useSWRConfig();
  const { isSingleUnitProfile } = useIsSingleUnitProfile();
  const { propertiesRefetch } = useFetchProperties();

  const properties = useSelector(selectProperties);
  const selectedProperty = useSelector(selectProperty);
  const allTenants = useSelector(selectTenants) || [];
  const { isLoading: loadingTenants } = useFetchAllTenants();
  const theme = useTheme();
  const [loading, setLoading] = useState(true);
  const [sendingInvite, setSendingInvite] = useState({});
  const [editingTenantIndex, setEditingTenantIndex] = useState(null); // Track which tenant is being edited
  const [removeConfirmOpen, setRemoveConfirmOpen] = useState(false);
  const [tenantToRemove, setTenantToRemove] = useState(null); // { index, tenant }
  const [tenantInvites, setTenantInvites] = useState({}); // Map of tenantId -> invites array
  const [resendingInvites, setResendingInvites] = useState({}); // Map of tenantId -> boolean
  const prevTenantEditDrawerOpen = useRef(drawer.isOpenTenantEdit);
  const [addTenantDialogOpen, setAddTenantDialogOpen] = useState(false);
  const [addExistingTenantDialogOpen, setAddExistingTenantDialogOpen] = useState(false);
  const [tenantSearchQuery, setTenantSearchQuery] = useState('');

  // Find the lease from properties
  const currentLease = useMemo(() => {
    if (!properties) return null;
    return properties
      ?.flatMap((p) =>
        (p.units || [])
          .filter((u) => u.lease)
          .map((u) => ({
            ...u.lease,
            unit: u,
            propertyName: p.name,
            propertyId: p.id,
            unitId: u.id
          }))
      )
      ?.find((l) => l?.id?.toString() === leaseId);
  }, [properties, leaseId]);

  // Set lease and property in Redux on mount.
  useEffect(() => {
    if (currentLease) {
      const property = properties?.find((p) => p.id === currentLease.propertyId);
      if (property) {
        dispatch(setProperty(property));
        // Set unit if available
        if (currentLease.unitId) {
          const unit = property.units?.find((u) => u.id === currentLease.unitId);
          if (unit) {
            dispatch(setUnit(unit));
          }
        }
      }
      dispatch(setLease(currentLease));

      setLoading(false);
    } else if (properties && properties.length > 0) {
      setLoading(false);
    }
  }, [currentLease, properties, dispatch]);

  const propertyOptions = useMemo(
    () =>
      (properties || []).map((p) => ({
        value: Number(p.value ?? p.id),
        label: p.label ?? p.name ?? String(p.id)
      })),
    [properties]
  );

  // Build initial values from existing lease
  const initialValues = useMemo(() => {
    if (!currentLease) return {};
    return {
      propertyId: currentLease.propertyId || selectedProperty?.id || '',
      unitId: currentLease.unitId || '',
      leaseStartDate: toInputDate(new Date(currentLease.startDate)),
      leaseEndDate: toInputDate(new Date(currentLease.endDate)),
      rentFrequency: currentLease.rentFrequency?.toLowerCase() ?? 'monthly',
      rentDueDay: currentLease.rentDueDay ?? 1,
      leaseLength: currentLease.leaseLength ?? 12,
      rentAmount: currentLease.rentAmount ?? '',
      tenants: (currentLease.tenants || []).map((t) => {
        return {
          id: t.id,
          firstname: t.firstname || t.firstName || '',
          lastname: t.lastname || t.lastName || '',
          email: t.email || '',
          phoneNumber: t.phoneNumber || t.phone || '',
          userId: t.userId || null
        };
      })
    };
  }, [currentLease, selectedProperty]);

  const formik = useFormik({
    initialValues,
    validationSchema: LeaseSchema,
    enableReinitialize: true,
    onSubmit: async (values, { setSubmitting, setTouched }) => {
      console.log('Form submission started', { values, currentLease });
      
      // Mark all fields as touched so validation errors show
      const allTouched = {};
      if (values.tenants) {
        values.tenants.forEach((_, index) => {
          allTouched[`tenants.${index}.firstname`] = true;
          allTouched[`tenants.${index}.lastname`] = true;
          allTouched[`tenants.${index}.email`] = true;
          allTouched[`tenants.${index}.phoneNumber`] = true;
        });
      }
      setTouched(allTouched, false);

      try {
        if (!currentLease || !currentLease.id) {
          console.error('Current lease is missing:', currentLease);
          openSnackbar({
            open: true,
            message: 'Lease not found. Please refresh the page.',
            variant: 'alert',
            alert: { color: 'error' }
          });
          setSubmitting(false);
          return;
        }

        const property = properties.find((p) => Number(p.id) === Number(values.propertyId));

        if (!property) {
          openSnackbar({
            open: true,
            message: 'Property not found. Please select a valid property.',
            variant: 'alert',
            alert: { color: 'error' }
          });
          setSubmitting(false);
          return;
        }

        // Check if property is single family
        const propertyType = property?.propertyType?.toLowerCase();
        const isPropertySingleFamily = isDetachedSingleUnitType(propertyType);

        // Update lease (preserve organizationId so it is never sent as null)
        const organizationId = currentLease?.organizationId ?? currentLease?.OrganizationId ?? property?.organizationId ?? getActiveOrganizationId(user);
        const payload = {
          Id: currentLease.id,
          PropertyId: Number(currentLease.propertyId),
          UnitId: isPropertySingleFamily ? property?.units?.[0]?.id || 0 : Number(currentLease.unitId || 0),
          StartDate: new Date(currentLease.startDate),
          EndDate: new Date(currentLease.endDate),
          RentAmount: Number(values.rentAmount),
          LeaseLength: Number(currentLease.leaseLength),
          RentFrequency: values.rentFrequency === 'monthly' ? 'Monthly' : values.rentFrequency === 'quarterly' ? 'Quarterly' : 'Yearly',
          RentDueDay: Number(values.rentDueDay),
          ...(organizationId != null && organizationId !== '' && { organizationId: Number(organizationId) })
        };

        await dispatch(addOrUpdateLease(payload));

        // Tenant records stay independent from portal accounts. Tenants create their
        // own accounts only after accepting an invitation.
        const newlyAddedTenants = [];

        // Update/add tenants
        for (const tenant of values.tenants) {
          const tenantPayload = {
            Id: tenant.id || null,
            LeaseId: currentLease.id,
            UnitId: isPropertySingleFamily ? property?.units?.[0]?.id || 0 : Number(values.unitId || 0),
            Firstname: tenant.firstname,
            Lastname: tenant.lastname,
            Email: tenant.email || null,
            PhoneNumber: tenant.phoneNumber || null
          };

          // Existing account links are retained by the API. New tenant records do
          // not supply a UserId and cannot create an account from this workflow.
          try {
            await dispatch(addOrUpdateTenant(tenantPayload));
          } catch (tenantError) {
            throw tenantError;
          }
        }

        // Send lease added notifications to existing tenants who were newly added
        for (const { tenantId, leaseId } of newlyAddedTenants) {
          try {
            await axiosServices.post(`/api/lease/${leaseId}/notify-tenant/${tenantId}`);
          } catch (notifyError) {
            console.error(`Error sending lease added notification to tenant ${tenantId}:`, notifyError);
            // Don't fail the save if notification fails
          }
        }

        await mutate(dashboardEndpoints.summary(user.id));
        await propertiesRefetch();


        openSnackbar({
          open: true,
          message: 'Lease updated successfully.',
          variant: 'alert',
          alert: { color: 'success' }
        });

        // Exit tenant edit mode if any tenant was being edited (inline editing)
        if (editingTenantIndex !== null) {
          setEditingTenantIndex(null);
        }

        // Close tenant edit drawer if it's open
        if (drawer.isOpenTenantEdit) {
          drawer.closeTenantEditDrawer();
        }

        // Navigate back to the lease page after successful save
        navigate(`/landlord/leases/${leaseId}`);
      } catch (error) {
        console.error(error);

        openSnackbar({
          open: true,
          message: error?.response?.data?.message || 'Failed to update lease.',
          variant: 'alert',
          alert: { color: 'error' }
        });
      } finally {
        setSubmitting(false);
      }
    }
  });

  const { values, errors, touched, handleSubmit, isSubmitting, setFieldValue, validateForm, submitCount } = formik;

  // Memoize setFieldValue callback to prevent tenant cards from re-rendering unnecessarily
  const memoizedSetFieldValue = useCallback(
    (name, value) => {
      setFieldValue(name, value);
    },
    [setFieldValue]
  );

  // Recompute end date when start/length changes
  useEffect(() => {
    const len = Number(values.leaseLength || 0);
    if (len === 0) return;
    const start = values.leaseStartDate ? new Date(values.leaseStartDate) : null;
    if (!start) return;
    const end = addMonths(start, len);
    const formatted = toInputDate(end);
    if (formatted !== values.leaseEndDate) {
      setFieldValue('leaseEndDate', formatted, false);
    }
  }, [values.leaseStartDate, values.leaseLength, values.leaseEndDate, setFieldValue]);

  // Unit options from selected property
  const currentProperty = useMemo(() => {
    if (selectedProperty?.id === Number(values.propertyId)) return selectedProperty;
    return properties?.find((p) => Number(p.id) === Number(values.propertyId));
  }, [selectedProperty, values.propertyId, properties]);

  // Check if current property is single family
  const isSingleFamilyProperty = useMemo(() => {
    if (!currentProperty) return false;
    const propertyType = currentProperty.propertyType?.toLowerCase();
    return isDetachedSingleUnitType(propertyType);
  }, [currentProperty]);

  const unitOptions = useMemo(() => {
    if (!currentProperty?.units || currentProperty.units.length === 0) return [];
    return currentProperty.units.map((u) => ({
      label: u.name || `Unit ${u.id}`,
      id: u.id
    }));
  }, [currentProperty]);

  const selectedUnit = useMemo(() => {
    if (!values.unitId) return null;
    return unitOptions.find((u) => String(u.id) === String(values.unitId)) || null;
  }, [values.unitId, unitOptions]);

  // Auto-set unitId for single family properties, or clear if property changes
  useEffect(() => {
    if (currentProperty) {
      if (isSingleFamilyProperty) {
        // Auto-select first unit for single family properties
        const firstUnit = currentProperty.units?.[0];
        if (firstUnit && String(values.unitId) !== String(firstUnit.id)) {
          setFieldValue('unitId', firstUnit.id);
        }
      } else {
        // For multi-unit properties, check if current unitId is valid
        const currentUnit = currentProperty.units?.find((u) => String(u.id) === String(values.unitId));
        if (!currentUnit) {
          setFieldValue('unitId', '');
        }
      }
    }
  }, [currentProperty, isSingleFamilyProperty, setFieldValue]); // eslint-disable-line react-hooks/exhaustive-deps

  // Refetch properties when tenant edit drawer closes
  useEffect(() => {
    if (prevTenantEditDrawerOpen.current && !drawer.isOpenTenantEdit) {
      propertiesRefetch();
      // Reload form values from updated properties
      const updatedLease = properties
        ?.flatMap((p) =>
          (p.units || [])
            .filter((u) => u.lease)
            .map((u) => ({
              ...u.lease,
              unit: u,
              propertyName: p.name,
              propertyId: p.id,
              unitId: u.id
            }))
        )
        ?.find((l) => l?.id?.toString() === leaseId);

      if (updatedLease && formik) {
        const updatedValues = {
          propertyId: updatedLease.propertyId || selectedProperty?.id || '',
          unitId: updatedLease.unitId || '',
          leaseStartDate: toInputDate(new Date(updatedLease.startDate)),
          leaseEndDate: toInputDate(new Date(updatedLease.endDate)),
          rentFrequency: updatedLease.rentFrequency?.toLowerCase() ?? 'monthly',
          rentDueDay: updatedLease.rentDueDay ?? 1,
          leaseLength: updatedLease.leaseLength ?? 12,
          rentAmount: updatedLease.rentAmount ?? '',
          tenants: (updatedLease.tenants || []).map((t) => ({
            id: t.id,
            firstname: t.firstname || t.firstName || '',
            lastname: t.lastname || t.lastName || '',
            email: t.email || '',
            phoneNumber: t.phoneNumber || t.phone || '',
            userId: t.userId || null
          }))
        };
        formik.setValues(updatedValues);
      }
    }
    prevTenantEditDrawerOpen.current = drawer.isOpenTenantEdit;
  }, [drawer.isOpenTenantEdit, propertiesRefetch, properties, leaseId, selectedProperty, formik]);

  // Fetch invites when editing a tenant so the landlord can explicitly send or resend one.
  useEffect(() => {
    const fetchTenantInvites = async () => {
      if (editingTenantIndex !== null && values.tenants && values.tenants[editingTenantIndex]?.id) {
        const tenant = values.tenants[editingTenantIndex];
        const tenantId = tenant.id;

        try {
          const response = await tenantInviteAPI.getInvitesByTenantId(tenantId);
          if (response.success && response.data) {
            setTenantInvites((prev) => ({
              ...prev,
              [tenantId]: response.data
            }));

          }
        } catch (error) {
          console.error('Error fetching tenant invites:', error);
        }
      }
    };

    fetchTenantInvites();
  }, [editingTenantIndex, values.tenants]);

  // Handler to open AddTenantDialog with property and unit preselected
  // MUST be defined before early return to avoid hooks order violation
  const handleOpenAddTenantDialog = useCallback(() => {
    if (currentLease) {
      const property = properties?.find((p) => p.id === currentLease.propertyId);
      if (property) {
        dispatch(setProperty(property));
        // Set unit if available
        if (currentLease.unitId) {
          const unit = property.units?.find((u) => u.id === currentLease.unitId);
          if (unit) {
            dispatch(setUnit(unit));
          }
        }
      }
      setAddTenantDialogOpen(true);
    }
  }, [currentLease, properties, dispatch]);

  // Filter available tenants - show all tenants (they can have multiple leases)
  const availableTenants = useMemo(() => {
    if (!allTenants || allTenants.length === 0) return [];
    
    // Since tenants can have multiple leases (many-to-many), show all tenants
    // Filter out only tenants that are already in the current lease form
    const currentLeaseTenantIds = new Set(
      (values.tenants || []).map(t => t.id || t.Id).filter(Boolean)
    );
    
    return allTenants.filter(tenant => {
      const tenantId = tenant.id || tenant.Id;
      // Exclude tenants already added to this lease form
      return !currentLeaseTenantIds.has(tenantId);
    });
  }, [allTenants, values.tenants]);

  // Filter tenants based on search query
  const filteredAvailableTenants = useMemo(() => {
    if (!tenantSearchQuery.trim()) return availableTenants;
    
    const query = tenantSearchQuery.toLowerCase().trim();
    return availableTenants.filter(tenant => {
      const firstname = (tenant.firstname || tenant.Firstname || '').toLowerCase();
      const lastname = (tenant.lastname || tenant.Lastname || '').toLowerCase();
      const email = (tenant.email || tenant.Email || '').toLowerCase();
      
      return firstname.includes(query) || 
             lastname.includes(query) || 
             email.includes(query) ||
             `${firstname} ${lastname}`.includes(query);
    });
  }, [availableTenants, tenantSearchQuery]);

  // Handler to add existing tenant to the form
  const handleAddExistingTenant = useCallback((tenant) => {
    // Check if tenant is already in the form
    const isAlreadyAdded = values.tenants.some(t => t.id === tenant.id || t.Id === tenant.id);
    if (isAlreadyAdded) {
      openSnackbar({
        open: true,
        message: 'This tenant is already added to the lease',
        variant: 'alert',
        alert: { color: 'warning' }
      });
      return;
    }

    // Add tenant to form
    const newTenant = {
      id: tenant.id || tenant.Id,
      firstname: tenant.firstname || tenant.Firstname || '',
      lastname: tenant.lastname || tenant.Lastname || '',
      email: tenant.email || tenant.Email || '',
      phoneNumber: tenant.phoneNumber || tenant.PhoneNumber || '',
      userId: tenant.userId || tenant.UserId || null
    };

    setFieldValue('tenants', [...values.tenants, newTenant]);
    setAddExistingTenantDialogOpen(false);
    setTenantSearchQuery('');
    
    openSnackbar({
      open: true,
      message: 'Tenant added to lease',
      variant: 'alert',
      alert: { color: 'success' }
    });
  }, [values.tenants, setFieldValue]);

  if (loading || !currentLease) {
    return (
      <Box sx={{ display: 'flex', justifyContent: 'center', alignItems: 'center', minHeight: '400px' }}>
        <CircularProgress />
      </Box>
    );
  }

  const handleSendInvite = async (tenant) => {
    if (!tenant.email) {
      openSnackbar({
        open: true,
        message: 'Tenant must have an email address to send invite',
        variant: 'alert',
        alert: { color: 'error' }
      });
      return;
    }

    if (!tenant.id) {
      openSnackbar({
        open: true,
        message: 'Please save the tenant first before sending an invite',
        variant: 'alert',
        alert: { color: 'error' }
      });
      return;
    }

    try {
      setSendingInvite((prev) => ({ ...prev, [tenant.id]: true }));
      const response = await tenantInviteAPI.createTenantInvite({
        tenantId: tenant.id,
        email: tenant.email
      });

      if (response.success) {
        openSnackbar({
          open: true,
          message: 'Invite sent successfully!',
          variant: 'alert',
          alert: { color: 'success' }
        });
        await propertiesRefetch();

        // Refresh invites and update original method
        const refreshResponse = await tenantInviteAPI.getInvitesByTenantId(tenant.id);
        if (refreshResponse.success && refreshResponse.data) {
          setTenantInvites((prev) => ({
            ...prev,
            [tenant.id]: refreshResponse.data
          }));
          setOriginalAccountMethods((prev) => ({
            ...prev,
            [tenant.id]: 'invite'
          }));
        }
      } else {
        openSnackbar({
          open: true,
          message: response.message || 'Failed to send invite',
          variant: 'alert',
          alert: { color: 'error' }
        });
      }
    } catch (error) {
      openSnackbar({
        open: true,
        message: error?.response?.data?.message || 'Failed to send invite',
        variant: 'alert',
        alert: { color: 'error' }
      });
    } finally {
      setSendingInvite((prev) => ({ ...prev, [tenant.id]: false }));
    }
  };

  const handleResendInvite = async (tenant) => {
    if (!tenant.id) return;

    const invites = tenantInvites[tenant.id] || [];
    const latestInvite = invites.length > 0 ? invites[0] : null;

    if (!latestInvite) return;

    try {
      setResendingInvites((prev) => ({ ...prev, [tenant.id]: true }));
      const response = await tenantInviteAPI.resendInvite(latestInvite.id);

      if (response.success) {
        openSnackbar({
          open: true,
          message: 'Invite resent successfully!',
          variant: 'alert',
          alert: { color: 'success' }
        });

        // Refresh invites
        const refreshResponse = await tenantInviteAPI.getInvitesByTenantId(tenant.id);
        if (refreshResponse.success && refreshResponse.data) {
          setTenantInvites((prev) => ({
            ...prev,
            [tenant.id]: refreshResponse.data
          }));
        }
      } else {
        openSnackbar({
          open: true,
          message: response.message || 'Failed to resend invite',
          variant: 'alert',
          alert: { color: 'error' }
        });
      }
    } catch (error) {
      openSnackbar({
        open: true,
        message: error?.response?.data?.message || 'Failed to resend invite',
        variant: 'alert',
        alert: { color: 'error' }
      });
    } finally {
      setResendingInvites((prev) => ({ ...prev, [tenant.id]: false }));
    }
  };

  const handleRemoveTenant = (index, tenant) => {
    setTenantToRemove({ index, tenant });
    setRemoveConfirmOpen(true);
  };

  const handleConfirmRemove = async () => {
    if (!tenantToRemove || !currentLease) return;

    const { index, tenant } = tenantToRemove;
    const tenantId = tenant.id;
    const leaseId = currentLease.id;

    try {
      // Remove the tenant from this specific lease only (not from all leases)
      // This only removes the TenantLease relationship, preserving the tenant record
      if (tenantId && leaseId) {
        const response = await axiosServices.delete(`/api/lease/${leaseId}/tenants/${tenantId}`);
        
        if (response.data?.success) {
          // Remove from form array after successful removal
          const newTenants = values.tenants.filter((_, i) => i !== index);
          setFieldValue('tenants', newTenants);
        } else {
          throw new Error(response.data?.message || 'Failed to remove tenant from lease');
        }
      }

      // Refresh properties to get updated data
      await propertiesRefetch();

      openSnackbar({
        open: true,
        message: 'Tenant removed from lease successfully.',
        variant: 'alert',
        alert: { color: 'success' }
      });

      // If tenant was in edit mode, exit edit mode
      if (editingTenantIndex === index) {
        setEditingTenantIndex(null);
      }
    } catch (error) {
      console.error('Error removing tenant:', error);
      openSnackbar({
        open: true,
        message: error?.response?.data?.message || 'Failed to remove tenant.',
        variant: 'alert',
        alert: { color: 'error' }
      });
    } finally {
      setRemoveConfirmOpen(false);
      setTenantToRemove(null);
    }
  };

  return (
    <Box>
      {/* Header */}
      <Box sx={{ mb: 3 }}>
        <Stack spacing={2}>
          <Stack direction="row" spacing={2} alignItems="center">
            <IconButton onClick={() => navigate(`/landlord/leases/${leaseId}`)}>
              <ArrowLeftOutlined />
            </IconButton>
            <Box
              sx={{
                width: 48,
                height: 48,
                borderRadius: 2,
                bgcolor: alpha(theme.palette.primary.main, 0.1),
                display: 'flex',
                alignItems: 'center',
                justifyContent: 'center',
                flexShrink: 0
              }}
            >
              <FileTextOutlined style={{ fontSize: 24, color: theme.palette.primary.main }} />
            </Box>
            <Box sx={{ flex: 1, minWidth: 0 }}>
              <Typography variant="h4" fontWeight="bold">
                Edit Lease
              </Typography>
              {currentLease && (
                <Typography variant="body2" color="text.secondary" sx={{ mt: 0.5 }}>
                  {currentLease.propertyName || 'Property'}
                  {currentLease.unit?.name && ` • ${currentLease.unit.name}`}
                </Typography>
              )}
            </Box>
          </Stack>
        </Stack>
      </Box>

      <Divider sx={{ mb: 3 }} />

      <FormikProvider value={formik}>
        <LocalizationProvider dateAdapter={AdapterDateFns}>
          <Form noValidate autoComplete="off" onSubmit={handleSubmit}>
            <Grid container spacing={3}>
              {/* Lease Information */}
              <Grid size={12}>
                <Paper
                  variant="outlined"
                  sx={{
                    p: 3,
                    borderRadius: 2,
                    bgcolor: (t) => alpha(t.palette.background.paper, 0.6),
                    border: (theme) => `1px solid ${alpha(theme.palette.divider, 0.1)}`,
                    boxShadow: (t) => `0 2px 8px ${alpha(t.palette.common.black, 0.04)}`
                  }}
                >
                  <Typography variant="h6" fontWeight={700} sx={{ mb: 3 }}>
                    Lease Information
                  </Typography>

                  <Grid container spacing={3}>
                    <Grid size={{ xs: 12, md: 6 }}>
                      <FormSelect
                        name="propertyId"
                        label="Property"
                        options={propertyOptions}
                        value={values.propertyId}
                        setFieldValue={(n, v) => {
                          setFieldValue('propertyId', v);
                          setFieldValue('unitId', '');
                        }}
                        touched={touched.propertyId}
                        errorText={errors.propertyId}
                        placeholder="Select property"
                        valueType="number"
                        displayEmpty
                        disabled={true}
                      />
                    </Grid>
                    {!isSingleFamilyProperty && (
                      <Grid size={{ xs: 12, md: 6 }}>
                        <Stack spacing={1}>
                          <Typography variant="body2" fontWeight={600} color="text.primary">
                            Unit Number
                          </Typography>
                          <Autocomplete
                            options={unitOptions}
                            width="100%"
                            label="Select Unit"
                            value={selectedUnit}
                            onChange={(_, value) => {
                              setFieldValue('unitId', value?.id || '');
                            }}
                            isOptionEqualToValue={(opt, val) => String(opt.id) === String(val.id)}
                            getOptionLabel={(option) => option?.label ?? ''}
                            disabled={true}
                            disablePortal={false}
                            sx={{
                              '& .MuiOutlinedInput-root': {
                                borderRadius: 1.5
                              }
                            }}
                          />
                          {touched.unitId && errors.unitId && (
                            <Typography variant="caption" color="error" sx={{ mt: 0.5, ml: 1.75 }}>
                              {errors.unitId}
                            </Typography>
                          )}
                        </Stack>
                      </Grid>
                    )}

                    <Grid size={{ xs: 12, md: 6 }}>
                      <FormInput
                        name="leaseStartDate"
                        label="Lease Start Date"
                        type="date"
                        value={values.leaseStartDate}
                        setFieldValue={setFieldValue}
                        touched={Boolean(touched.leaseStartDate)}
                        errorText={errors.leaseStartDate}
                        disabled={true}
                      />
                    </Grid>
                    <Grid size={{ xs: 12, md: 6 }}>
                      <FormInput
                        name="leaseEndDate"
                        label="Lease End Date"
                        type="date"
                        value={values.leaseEndDate}
                        setFieldValue={setFieldValue}
                        touched={Boolean(touched.leaseEndDate)}
                        errorText={errors.leaseEndDate}
                        disabled={true}
                      />
                    </Grid>

                    <Grid size={{ xs: 12, md: 6 }}>
                      <FormInput
                        name="rentAmount"
                        label="Rent Amount"
                        type="text"
                        valueType="currency"
                        placeholder="e.g. 1500"
                        value={values.rentAmount}
                        setFieldValue={setFieldValue}
                        touched={Boolean(touched.rentAmount)}
                        errorText={errors.rentAmount}
                      />
                    </Grid>

                    <Grid size={{ xs: 12, md: 6 }}>
                      <FormSelect
                        name="rentFrequency"
                        label="Rent Frequency"
                        options={rentFrequencyOptions}
                        value={values.rentFrequency}
                        setFieldValue={setFieldValue}
                        touched={touched.rentFrequency}
                        errorText={errors.rentFrequency}
                        placeholder="Select frequency"
                        valueType="string"
                        displayEmpty
                      />
                    </Grid>

                    <Grid size={{ xs: 12, md: 6 }}>
                      <FormSelect
                        name="rentDueDay"
                        label="Rent Due Day"
                        options={rentDueDayOptions}
                        value={values.rentDueDay}
                        setFieldValue={setFieldValue}
                        touched={touched.rentDueDay}
                        errorText={errors.rentDueDay}
                        placeholder="Select due day"
                        valueType="number"
                        displayEmpty
                      />
                    </Grid>

                    <Grid size={{ xs: 12, md: 6 }}>
                      <FormSelect
                        name="leaseLength"
                        label="Lease Length"
                        options={leaseLengthOptions}
                        value={values.leaseLength}
                        setFieldValue={(n, v) => {
                          const len = Number(v);
                          setFieldValue('leaseLength', len);
                          if (len > 0 && values.leaseStartDate) {
                            const nextEnd = toInputDate(addMonths(new Date(values.leaseStartDate), len));
                            setFieldValue('leaseEndDate', nextEnd);
                          }
                        }}
                        touched={touched.leaseLength}
                        errorText={errors.leaseLength}
                        placeholder="Select lease length"
                        valueType="number"
                        displayEmpty
                        disabled={true}
                      />
                    </Grid>
                  </Grid>
                </Paper>
              </Grid>

              {/* Tenants */}
              <Grid size={12}>
                <Paper
                  variant="outlined"
                  sx={{
                    p: 3,
                    borderRadius: 2,
                    bgcolor: (t) => alpha(t.palette.background.paper, 0.6),
                    border: (theme) => `1px solid ${alpha(theme.palette.divider, 0.1)}`,
                    boxShadow: (t) => `0 2px 8px ${alpha(t.palette.common.black, 0.04)}`
                  }}
                >
                  <Stack direction="row" spacing={1} alignItems="center" justifyContent="space-between" sx={{ mb: 3 }}>
                    <Typography variant="h6" fontWeight={700}>
                      Tenants
                    </Typography>
                    <Stack direction="row" spacing={1}>
                      <Button
                        variant="outlined"
                        size="small"
                        startIcon={<UserAddOutlined />}
                        onClick={() => setAddExistingTenantDialogOpen(true)}
                        sx={{ textTransform: 'none' }}
                      >
                        Add Existing Tenant
                      </Button>
                      <Button
                        variant="contained"
                        size="small"
                        startIcon={<PlusOutlined />}
                        onClick={handleOpenAddTenantDialog}
                        sx={{ textTransform: 'none' }}
                      >
                        Add New Tenant
                      </Button>
                    </Stack>
                  </Stack>

                  <FieldArray
                    name="tenants"
                    render={(arrayHelpers) => (
                      <Stack spacing={2}>
                        {values.tenants && values.tenants.length > 0 ? (
                          values.tenants.map((tenant, index) => {
                            const tenantErrors = errors.tenants?.[index];
                            const tenantTouched = touched.tenants?.[index];
                            const tenantId = tenant.id || tenant.tempId;
                            const isExistingTenant = !!tenant.id;
                            const isEditing = editingTenantIndex === index;
                            const showEditMode = !isExistingTenant || isEditing;

                            return (
                              <Card
                                key={tenantId}
                                variant="outlined"
                                sx={{
                                  bgcolor: (theme) => alpha(theme.palette.primary.main, 0.05),
                                  border: (theme) => `1px solid ${alpha(theme.palette.primary.main, 0.2)}`
                                }}
                              >
                                <CardContent sx={{ p: 2, '&:last-child': { pb: 2 } }}>
                                  <Stack spacing={2}>
                                    <Stack direction="row" spacing={1} alignItems="center" justifyContent="space-between">
                                      <Stack direction="row" spacing={1} alignItems="center">
                                        <UserOutlined style={{ fontSize: 16, color: '#1877F2' }} />
                                        <Typography variant="subtitle2" fontWeight={600}>
                                          {tenant.firstname || tenant.lastname
                                            ? `${tenant.firstname || ''} ${tenant.lastname || ''}`.trim()
                                            : `Tenant ${index + 1}`}
                                        </Typography>
                                      </Stack>
                                      <Stack direction="row" spacing={0.5}>
                                        {isExistingTenant && !isEditing && tenant.email && !tenant.userId && (
                                          <IconButton
                                            size="small"
                                            onClick={() => handleSendInvite(tenant)}
                                            disabled={sendingInvite[tenantId]}
                                            sx={{ color: 'success.main' }}
                                            title="Send Invite"
                                          >
                                            {sendingInvite[tenantId] ? (
                                              <ReloadOutlined style={{ fontSize: 14 }} spin />
                                            ) : (
                                              <SendOutlined style={{ fontSize: 14 }} />
                                            )}
                                          </IconButton>
                                        )}
                                        {isExistingTenant && !isEditing && (
                                          <IconButton
                                            size="small"
                                            onClick={() => setEditingTenantIndex(index)}
                                            sx={{ color: 'primary.main' }}
                                            title="Edit Tenant"
                                          >
                                            <EditOutlined style={{ fontSize: 14 }} />
                                          </IconButton>
                                        )}
                                        {isEditing && (
                                          <IconButton
                                            size="small"
                                            onClick={() => {
                                              setEditingTenantIndex(null);
                                            }}
                                            sx={{ color: 'success.main' }}
                                            title="Save Changes"
                                          >
                                            <CheckOutlined style={{ fontSize: 14 }} />
                                          </IconButton>
                                        )}
                                        {isEditing && (
                                          <IconButton
                                            size="small"
                                            onClick={() => {
                                              setEditingTenantIndex(null);
                                              // Reset tenant values if canceling edit of existing tenant
                                              if (isExistingTenant) {
                                                // Formik will handle the reset through its own state
                                              }
                                            }}
                                            sx={{ color: 'text.secondary' }}
                                            title="Cancel"
                                          >
                                            <CloseOutlined style={{ fontSize: 14 }} />
                                          </IconButton>
                                        )}
                                        <IconButton
                                          size="small"
                                          onClick={() => {
                                            if (isExistingTenant) {
                                              // For existing tenants, show confirmation dialog
                                              handleRemoveTenant(index, tenant);
                                            } else {
                                              // For new tenants (not saved), just remove from form
                                              if (isEditing) {
                                                setEditingTenantIndex(null);
                                              }
                                              arrayHelpers.remove(index);
                                            }
                                          }}
                                          sx={{ color: 'error.main' }}
                                          title="Remove Tenant"
                                        >
                                          <DeleteOutlined style={{ fontSize: 14 }} />
                                        </IconButton>
                                      </Stack>
                                    </Stack>

                                    {!showEditMode ? (
                                      // Read-only view for existing tenants
                                      <Stack spacing={1.5}>
                                        {tenant.email && (
                                          <Stack direction="row" spacing={1} alignItems="center">
                                            <MailOutlined style={{ fontSize: 14, color: '#41a541' }} />
                                            <Typography variant="body2">{tenant.email}</Typography>
                                          </Stack>
                                        )}
                                        {(tenant.phoneNumber || tenant.phone) && (
                                          <Stack direction="row" spacing={1} alignItems="center" justifyContent="space-between">
                                            <Stack direction="row" spacing={1} alignItems="center">
                                              <PhoneOutlined style={{ fontSize: 14, color: '#faad14' }} />
                                              <Typography variant="body2">
                                                {formatPhoneInput(tenant.phoneNumber || tenant.phone)}
                                              </Typography>
                                            </Stack>
                                            {(() => {
                                              const userId = tenant.userId || tenant.UserId;
                                              const hasAccount = !!userId; // If userId exists, they have an account
                                              return (
                                                <Chip
                                                  label={hasAccount ? 'Active' : 'No Account'}
                                                  color={hasAccount ? 'success' : 'default'}
                                                  size="small"
                                                  sx={{ fontWeight: 500 }}
                                                />
                                              );
                                            })()}
                                          </Stack>
                                        )}
                                        {!tenant.phoneNumber && (
                                          <Stack direction="row" spacing={1} alignItems="center" justifyContent="flex-end">
                                            {(() => {
                                              const userId = tenant.userId || tenant.UserId;
                                              const hasAccount = !!userId; // If userId exists, they have an account
                                              return (
                                                <Chip
                                                  label={hasAccount ? 'Active' : 'No Account'}
                                                  color={hasAccount ? 'success' : 'default'}
                                                  size="small"
                                                  sx={{ fontWeight: 500 }}
                                                />
                                              );
                                            })()}
                                          </Stack>
                                        )}
                                      </Stack>
                                    ) : (
                                      // Editable form view
                                      (() => {
                                        const hasAccount = Boolean(tenant.userId || tenant.UserId);
                                        const tenantInvitesList = tenant.id ? (tenantInvites[tenant.id] || []) : [];
                                        const latestInvite = tenantInvitesList.length > 0 ? tenantInvitesList[0] : null;
                                        const canResendInvite = !hasAccount && latestInvite && !latestInvite.isUsed;
                                        const canSendInvite = !hasAccount && !latestInvite && tenant.id;

                                        return (
                                          <Stack spacing={2}>
                                            {/* Portal access is always created by the tenant from an invite. */}
                                            {isExistingTenant && !hasAccount && (
                                              <Stack direction="row" spacing={2}>
                                                {canResendInvite && (
                                                  <Button
                                                    variant="outlined"
                                                    color="primary"
                                                    size="small"
                                                    startIcon={
                                                      resendingInvites[tenant.id] ? (
                                                        <CircularProgress size={16} />
                                                      ) : (
                                                        <SendOutlined />
                                                      )
                                                    }
                                                    onClick={() => handleResendInvite(tenant)}
                                                    disabled={resendingInvites[tenant.id]}
                                                  >
                                                    {resendingInvites[tenant.id] ? 'Resending...' : 'Re-send Invite Link'}
                                                  </Button>
                                                )}
                                                {canSendInvite && (
                                                  <Button
                                                    variant="outlined"
                                                    color="primary"
                                                    size="small"
                                                    startIcon={
                                                      sendingInvite[tenant.id] ? (
                                                        <CircularProgress size={16} />
                                                      ) : (
                                                        <SendOutlined />
                                                      )
                                                    }
                                                    onClick={() => handleSendInvite(tenant)}
                                                    disabled={sendingInvite[tenant.id] || !tenant.email}
                                                  >
                                                    {sendingInvite[tenant.id] ? 'Sending...' : 'Send Invite Link'}
                                                  </Button>
                                                )}
                                              </Stack>
                                            )}

                                            <Grid container spacing={2}>
                                              <Grid size={12}>
                                                <FormInput
                                                  name={`tenants.${index}.firstname`}
                                                  label="First Name"
                                                  value={tenant.firstname}
                                                  setFieldValue={memoizedSetFieldValue}
                                                  touched={submitCount > 0 && Boolean(tenantTouched?.firstname)}
                                                  errorText={submitCount > 0 ? tenantErrors?.firstname : undefined}
                                                />
                                              </Grid>
                                              <Grid size={12}>
                                                <FormInput
                                                  name={`tenants.${index}.lastname`}
                                                  label="Last Name"
                                                  value={tenant.lastname}
                                                  setFieldValue={memoizedSetFieldValue}
                                                  touched={submitCount > 0 && Boolean(tenantTouched?.lastname)}
                                                  errorText={submitCount > 0 ? tenantErrors?.lastname : undefined}
                                                />
                                              </Grid>
                                              <Grid size={12}>
                                                <FormInput
                                                  name={`tenants.${index}.email`}
                                                  label="Email"
                                                  type="email"
                                                  value={tenant.email}
                                                  setFieldValue={memoizedSetFieldValue}
                                                  touched={(submitCount > 0 && Boolean(tenantTouched?.email)) || Boolean(tenantTouched?.email)}
                                                  errorText={typeof tenantErrors?.email === 'string' ? tenantErrors.email : undefined}
                                                />
                                              </Grid>
                                              <Grid size={12}>
                                                <FormInput
                                                  name={`tenants.${index}.phoneNumber`}
                                                  label="Phone Number"
                                                  value={tenant.phoneNumber}
                                                  setFieldValue={memoizedSetFieldValue}
                                                  touched={submitCount > 0 && Boolean(tenantTouched?.phoneNumber)}
                                                  errorText={submitCount > 0 ? tenantErrors?.phoneNumber : undefined}
                                                  valueType="phone"
                                                />
                                              </Grid>

                                            </Grid>
                                          </Stack>
                                        );
                                      })()
                                    )}

                                    {/* Display validation errors at bottom of card - only after submit attempt */}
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
                                </CardContent>
                              </Card>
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
                            <UserOutlined style={{ fontSize: 32, color: 'rgba(0,0,0,0.12)', marginBottom: 8 }} />
                            <Typography variant="body2" color="text.secondary" sx={{ mb: 2 }}>
                              No tenants added yet.
                            </Typography>
                            <Button
                              variant="outlined"
                              size="small"
                              startIcon={<PlusOutlined />}
                              onClick={handleOpenAddTenantDialog}
                            >
                              Add New Tenant
                            </Button>
                          </Box>
                        )}
                      </Stack>
                    )}
                  />
                </Paper>
              </Grid>

              {/* Submit Button */}
              <Grid size={12}>
                <Stack direction="row" spacing={2} justifyContent="center" sx={{ mt: 4 }}>
                  <Button variant="outlined" onClick={() => navigate(`/landlord/leases/${leaseId}`)}>
                    Cancel
                  </Button>
                  <Button
                    type="submit"
                    variant="contained"
                    disabled={isSubmitting || !values.propertyId || !currentLease}
                    onClick={async (e) => {
                      // Prevent double submission
                      if (isSubmitting) {
                        e.preventDefault();
                        return;
                      }

                      console.log('Save button clicked', {
                        isSubmitting,
                        propertyId: values.propertyId,
                        currentLease: !!currentLease,
                        hasErrors: Object.keys(errors).length > 0,
                        errors,
                        touched,
                        values,
                        tenants: values.tenants?.map((t, idx) => ({
                          index: idx,
                          firstname: t.firstname,
                          lastname: t.lastname,
                          email: t.email,
                          userId: t.userId
                        }))
                      });

                      // Manually validate to see if there are any errors
                      const validationErrors = await validateForm();
                      console.log('Validation result:', validationErrors);

                      if (Object.keys(validationErrors).length > 0) {
                        console.warn('Form has validation errors, submission prevented:', validationErrors);
                        e.preventDefault();
                        // Log detailed tenant validation errors
                        if (validationErrors.tenants) {
                          validationErrors.tenants.forEach((tenantErrors, idx) => {
                            if (tenantErrors && Object.keys(tenantErrors).length > 0) {
                              console.warn(`Tenant ${idx} validation errors:`, tenantErrors);
                              console.log(`Tenant ${idx} data:`, values.tenants?.[idx]);
                            }
                          });
                        }
                      } else {
                        console.log('No validation errors, form should submit');
                      }
                    }}
                  >
                    {isSubmitting ? 'Saving...' : 'Save Changes'}
                  </Button>
                </Stack>
              </Grid>
            </Grid>
          </Form>
        </LocalizationProvider>
      </FormikProvider>

      <TenantEditDrawer />
      
      {/* Add Tenant Dialog */}
      <AddTenantDialog
        open={addTenantDialogOpen}
        onClose={() => {
          setAddTenantDialogOpen(false);
          // Clear property/unit selection when dialog closes
          // Don't clear if we're still on the lease edit page - keep them for context
        }}
        unitId={currentLease?.unitId || null}
        leaseId={currentLease?.id || currentLease?.Id || null}
        onSuccess={async (tenant, shouldReopenWizard) => {
          // If we're on a lease edit page, link the tenant to the lease's unit and lease
          // Note: unitId and leaseId are now passed directly to AddTenantDialog, so this update may not be needed
          // but keeping it for backwards compatibility in case tenant was created without these values
          if (currentLease && tenant) {
            try {
              const tenantId = tenant.id || tenant.Id;
              const tenantPayload = {
                Id: tenantId,
                LeaseId: currentLease.id,
                UnitId: currentLease.unitId,
                Firstname: tenant.firstname || tenant.Firstname || '',
                Lastname: tenant.lastname || tenant.Lastname || '',
                Email: tenant.email || tenant.Email || null,
                PhoneNumber: tenant.phoneNumber || tenant.PhoneNumber || null
              };
              
              // Update tenant to link to lease
              await axiosServices.put(`/api/tenant/${tenantId}`, tenantPayload);
            } catch (error) {
              console.error('Error linking tenant to lease:', error);
              // Don't show error to user - tenant was created successfully
              // They can manually link it later if needed
            }
          }
          
          // Refresh properties to get updated tenant list
          await propertiesRefetch();
          // The form will automatically update when properties are refetched
          // since currentLease is derived from properties
        }}
      />

      {/* Add Existing Tenant Dialog */}
      <Dialog
        open={addExistingTenantDialogOpen}
        onClose={() => {
          setAddExistingTenantDialogOpen(false);
          setTenantSearchQuery('');
        }}
        maxWidth="sm"
        fullWidth
        PaperProps={{
          sx: {
            borderRadius: 2,
            boxShadow: `0 8px 32px ${alpha(theme.palette.common.black, 0.2)}`
          }
        }}
      >
        <DialogTitle>
          <Stack direction="row" spacing={2} alignItems="center" justifyContent="space-between">
            <Typography variant="h6" fontWeight={600}>
              Add Existing Tenant
            </Typography>
            <IconButton
              size="small"
              onClick={() => {
                setAddExistingTenantDialogOpen(false);
                setTenantSearchQuery('');
              }}
            >
              <CloseOutlined />
            </IconButton>
          </Stack>
        </DialogTitle>
        <DialogContent>
          <Stack spacing={2} sx={{ mt: 1 }}>
            <TextField
              fullWidth
              placeholder="Search by first name, last name, or email"
              value={tenantSearchQuery}
              onChange={(e) => setTenantSearchQuery(e.target.value)}
              InputProps={{
                startAdornment: (
                  <InputAdornment position="start">
                    <SearchOutlined style={{ fontSize: 18, opacity: 0.6 }} />
                  </InputAdornment>
                )
              }}
              sx={{ mb: 2 }}
            />

            {loadingTenants ? (
              <Box sx={{ display: 'flex', justifyContent: 'center', py: 4 }}>
                <CircularProgress />
              </Box>
            ) : filteredAvailableTenants.length === 0 ? (
              <Box sx={{ textAlign: 'center', py: 4 }}>
                <UserOutlined style={{ fontSize: 48, opacity: 0.3, marginBottom: 16 }} />
                <Typography variant="body2" color="text.secondary">
                  {tenantSearchQuery.trim()
                    ? 'No tenants found matching your search'
                    : 'No available tenants. All tenants are already on a lease.'}
                </Typography>
              </Box>
            ) : (
              <List sx={{ maxHeight: 400, overflow: 'auto' }}>
                {filteredAvailableTenants.map((tenant) => {
                  const firstname = tenant.firstname || tenant.Firstname || '';
                  const lastname = tenant.lastname || tenant.Lastname || '';
                  const email = tenant.email || tenant.Email || '';
                  const name = `${firstname} ${lastname}`.trim() || 'Unnamed Tenant';
                  
                  return (
                    <ListItem
                      key={tenant.id || tenant.Id}
                      disablePadding
                      sx={{ mb: 1 }}
                    >
                      <ListItemButton
                        onClick={() => handleAddExistingTenant(tenant)}
                        sx={{
                          borderRadius: 1,
                          border: `1px solid ${alpha(theme.palette.divider, 0.1)}`,
                          '&:hover': {
                            bgcolor: alpha(theme.palette.primary.main, 0.08),
                            borderColor: theme.palette.primary.main
                          }
                        }}
                      >
                        <ListItemAvatar>
                          <Avatar sx={{ bgcolor: theme.palette.primary.main }}>
                            {name.charAt(0).toUpperCase()}
                          </Avatar>
                        </ListItemAvatar>
                        <ListItemText
                          primary={name}
                          secondary={email || 'No email'}
                        />
                      </ListItemButton>
                    </ListItem>
                  );
                })}
              </List>
            )}
          </Stack>
        </DialogContent>
        <DialogActions sx={{ p: 2 }}>
          <Button
            onClick={() => {
              setAddExistingTenantDialogOpen(false);
              setTenantSearchQuery('');
            }}
            variant="outlined"
            sx={{ textTransform: 'none' }}
          >
            Cancel
          </Button>
        </DialogActions>
      </Dialog>

      {/* Remove Tenant Confirmation Dialog */}
      <ConfirmationDialog
        open={removeConfirmOpen}
        onClose={() => {
          setRemoveConfirmOpen(false);
          setTenantToRemove(null);
        }}
        onConfirm={handleConfirmRemove}
        title="Remove Tenant"
        message={`Are you sure you want to remove ${tenantToRemove?.tenant?.firstname || ''} ${tenantToRemove?.tenant?.lastname || ''} from this lease? The tenant's account and historical documents will be preserved.`}
        confirmText="Remove"
        cancelText="Cancel"
        confirmColor="error"
      />
    </Box>
  );
}
