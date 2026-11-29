import { useState, useMemo, useEffect } from 'react';
import { useNavigate } from 'react-router-dom';
import {
  Box,
  Typography,
  Button,
  Stack,
  Chip,
  CircularProgress,
  IconButton,
  Tooltip,
  alpha,
  InputAdornment,
  Select,
  MenuItem,
  Pagination,
  Tabs,
  Tab,
  TextField,
  useTheme
} from '@mui/material';
import MainCard from 'components/MainCard';
import CircularWithPath from 'components/@extended/progress/CircularWithPath';
import ManagementPageHeader from 'components/headers/ManagementPageHeader';
import { paginateRows } from 'components/table/paginateRows.mjs';
import useFetchNotifications from 'hooks/useFetchNotifications';
import useFetchRentCollection from 'hooks/useFetchRentCollection';
import useFetchMaintenances from 'hooks/useFetchMaintenances';
import PropertySelect from 'components/PropertySelect';
import { useDispatch, useSelector } from 'react-redux';
import { selectProperty } from 'store/property/property.selector';
import { setProperty } from 'store/property/property.action';
import { setLease } from 'store/lease/lease.action';
import { formatDateAndTime } from 'utils/formatters';
import axiosServices from 'utils/axios';
import { openSnackbar } from 'api/snackbar';
import useAuth from 'hooks/useAuth';
import { filterControlSx, filterToolbarSearchSx, getFilterToolbarGridSx } from 'themes/filterControlStyles';
import { getManagementGridTableStyles } from 'themes/tableStyles';
import { recordTabsSx } from 'sections/landlord/property/recordTabsStyle';

// Icons
import SettingOutlined from '@ant-design/icons/SettingOutlined';
import BellOutlined from '@ant-design/icons/BellOutlined';
import MessageOutlined from '@ant-design/icons/MessageOutlined';
import DollarOutlined from '@ant-design/icons/DollarOutlined';
import ToolOutlined from '@ant-design/icons/ToolOutlined';
import CheckCircleOutlined from '@ant-design/icons/CheckCircleOutlined';
import FileTextOutlined from '@ant-design/icons/FileTextOutlined';
import CheckOutlined from '@ant-design/icons/CheckOutlined';
import DownOutlined from '@ant-design/icons/DownOutlined';
import SearchOutlined from '@ant-design/icons/SearchOutlined';

// ==============================|| NOTIFICATIONS PAGE ||============================== //

const getNotificationIcon = (type) => {
  const iconMap = {
    rent: DollarOutlined,
    maintenance: ToolOutlined,
    payment: CheckCircleOutlined,
    lease: FileTextOutlined,
    message: MessageOutlined,
    rentPaymentSetupReminder: DollarOutlined,
    default: BellOutlined
  };
  return iconMap[type] || iconMap.default;
};

const getNotificationIconColor = (type) => {
  const colorMap = {
    rent: 'primary.main',
    maintenance: 'warning.main',
    payment: 'success.main',
    lease: 'info.main',
    message: 'secondary.main',
    rentPaymentSetupReminder: 'primary.main'
  };
  return colorMap[type] || 'text.secondary';
};

const parseUtcDate = (dateStr) => {
  if (!dateStr) return null;
  let s = String(dateStr).trim();
  if (/^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}(\.\d+)?$/.test(s)) s += 'Z';
  return new Date(s);
};

const relativeTime = (dateStr) => {
  if (!dateStr) return '';
  const date = parseUtcDate(dateStr);
  const now = new Date();
  const diffMs = now - date;
  const diffMin = Math.floor(diffMs / 60000);
  const diffHr = Math.floor(diffMs / 3600000);
  const diffDays = Math.floor(diffMs / 86400000);

  if (diffMin < 1) return 'Just now';
  if (diffMin < 60) return `${diffMin}m ago`;
  if (diffHr < 24) return `${diffHr}h ago`;
  if (diffDays === 1) return `Yesterday at ${date.toLocaleTimeString('en-US', { hour: 'numeric', minute: '2-digit' })}`;
  if (diffDays < 7) return `${date.toLocaleDateString('en-US', { weekday: 'short' })} at ${date.toLocaleTimeString('en-US', { hour: 'numeric', minute: '2-digit' })}`;
  return formatDateAndTime(dateStr);
};

const getDateGroup = (dateStr) => {
  if (!dateStr) return 'Older';
  const date = parseUtcDate(dateStr);
  const now = new Date();
  const today = new Date(now.getFullYear(), now.getMonth(), now.getDate());
  const yesterday = new Date(today);
  yesterday.setDate(yesterday.getDate() - 1);
  const weekAgo = new Date(today);
  weekAgo.setDate(weekAgo.getDate() - 7);
  const notifDay = new Date(date.getFullYear(), date.getMonth(), date.getDate());

  if (notifDay >= today) return 'Today';
  if (notifDay >= yesterday) return 'Yesterday';
  if (notifDay >= weekAgo) return 'This Week';
  return 'Older';
};

const DATE_GROUP_ORDER = ['Today', 'Yesterday', 'This Week', 'Older'];
const PAGE_SIZE = 10;

function groupNotifications(notifications) {
  const groups = {};
  for (const notification of notifications) {
    const label = getDateGroup(notification.createdAt);
    (groups[label] ??= []).push(notification);
  }
  return DATE_GROUP_ORDER.filter((label) => groups[label]).map((label) => ({ label, items: groups[label] }));
}

export default function Notifications() {
  const navigate = useNavigate();
  const dispatch = useDispatch();
  const theme = useTheme();
  const tableStyles = getManagementGridTableStyles(theme);
  const { user } = useAuth();
  const { notifications, notificationsLoading, notificationsError, refetch } = useFetchNotifications();
  const [markingAsRead, setMarkingAsRead] = useState(null);
  const [markingAllAsRead, setMarkingAllAsRead] = useState(false);

  // Primary filter: read status tab
  const [filterReadStatus, setFilterReadStatus] = useState('all');
  // Secondary filters
  const [search, setSearch] = useState('');
  const [filterType, setFilterType] = useState('all');
  const [dateFrom, setDateFrom] = useState('');
  const [dateTo, setDateTo] = useState('');
  const [page, setPage] = useState(0);

  const { rentRecords } = useFetchRentCollection(null, true);
  const { maintenances, historyMaintenances } = useFetchMaintenances();
  const allMaintenances = useMemo(() => [...(maintenances || []), ...(historyMaintenances || [])], [maintenances, historyMaintenances]);

  const selectedProperty = useSelector(selectProperty);
  const selectedPropertyId = selectedProperty?.id;
  const searchQuery = search.trim().toLowerCase();
  const hasFilters = Boolean(searchQuery || selectedProperty?.id || filterType !== 'all' || dateFrom || dateTo);

  useEffect(() => {
    dispatch(setProperty(null));
  }, [dispatch]);

  useEffect(() => {
    setPage(0);
  }, [searchQuery, filterType, filterReadStatus, selectedPropertyId, dateFrom, dateTo]);

  const resetFilters = () => {
    setSearch('');
    setFilterType('all');
    setDateFrom('');
    setDateTo('');
    if (selectedPropertyId) {
      dispatch(setProperty(null));
      dispatch(setLease({}));
    }
  };

  const handleMarkAsRead = async (notificationId) => {
    try {
      setMarkingAsRead(notificationId);
      await axiosServices.post(`/api/notifications/mark-read/${notificationId}`);
      await refetch();
    } catch (error) {
      openSnackbar({ open: true, message: 'Failed to mark notification as read', variant: 'alert', alert: { color: 'error' } });
    } finally {
      setMarkingAsRead(null);
    }
  };

  const handleMarkAllAsRead = async () => {
    if (!user?.id) return;
    try {
      setMarkingAllAsRead(true);
      await axiosServices.post(`/api/notifications/mark-all-read`);
      await refetch();
      openSnackbar({ open: true, message: 'All notifications marked as read', variant: 'alert', alert: { color: 'success' } });
    } catch (error) {
      openSnackbar({ open: true, message: 'Failed to mark all notifications as read', variant: 'alert', alert: { color: 'error' } });
    } finally {
      setMarkingAllAsRead(false);
    }
  };

  const handleNotificationClick = async (notification) => {
    if (!notification.isRead) await handleMarkAsRead(notification.id);

    switch (notification.type) {
      case 'rent':
      case 'payment': {
        if (notification.title === 'Deposit Received' && notification.relatedId) {
          navigate(`/landlord/leases/${notification.relatedId}`);
          break;
        }
        let leaseId = null;
        if (notification.relatedId && rentRecords?.length > 0) {
          const rentRecord = rentRecords.find((r) => r.leaseId === notification.relatedId || r.id === notification.relatedId);
          leaseId = rentRecord?.leaseId;
        }
        navigate(leaseId ? `/landlord/leases/${leaseId}` : '/landlord/leases');
        break;
      }
      case 'maintenance':
        if (notification.relatedId) navigate(`/landlord/maintenance/${notification.relatedId}`);
        break;
      case 'lease':
        if (notification.relatedId) navigate(`/landlord/leases/${notification.relatedId}`);
        break;
      case 'rentPaymentSetupReminder':
        if (notification.relatedId) navigate(`/landlord/property/${notification.relatedId}`);
        break;
      default:
        break;
    }
  };

  const getNotificationPropertyId = useMemo(() => {
    return (notification) => {
      if (notification.type === 'rent' || notification.type === 'payment') {
        let propertyId = notification.propertyId || notification.metadata?.propertyId;
        if (!propertyId && notification.relatedId && rentRecords?.length > 0) {
          const rentRecord = rentRecords.find((r) => r.leaseId === notification.relatedId || r.id === notification.relatedId);
          propertyId = rentRecord?.propertyId || notification.relatedId;
        } else if (!propertyId) {
          propertyId = notification.relatedId;
        }
        return propertyId;
      }
      if (notification.type === 'maintenance' && notification.relatedId) {
        const m = allMaintenances.find((m) => m.id === notification.relatedId);
        return m?.propertyId || null;
      }
      if (notification.type === 'rentPaymentSetupReminder' && notification.relatedId) return notification.relatedId;
      return null;
    };
  }, [rentRecords, allMaintenances]);

  const filteredNotifications = useMemo(() => {
    if (!notifications?.length) return [];
    let filtered = notifications;

    if (filterReadStatus === 'unread') filtered = filtered.filter((n) => !n.isRead);
    else if (filterReadStatus === 'read') filtered = filtered.filter((n) => n.isRead);

    if (searchQuery) {
      filtered = filtered.filter((n) => [n.title, n.message].some((text) => text?.toLowerCase().includes(searchQuery)));
    }

    if (filterType !== 'all') filtered = filtered.filter((n) => n.type?.toLowerCase() === filterType.toLowerCase());

    if (selectedPropertyId) {
      filtered = filtered.filter((n) => {
        const pid = getNotificationPropertyId(n);
        return pid && String(pid) === String(selectedPropertyId);
      });
    }

    if (dateFrom || dateTo) {
      filtered = filtered.filter((n) => {
        if (!n.createdAt) return false;
        const d = new Date(n.createdAt);
        d.setHours(0, 0, 0, 0);
        if (dateFrom) {
          const from = new Date(dateFrom);
          from.setHours(0, 0, 0, 0);
          if (d < from) return false;
        }
        if (dateTo) {
          const to = new Date(dateTo);
          to.setHours(23, 59, 59, 999);
          if (d > to) return false;
        }
        return true;
      });
    }

    return filtered;
  }, [notifications, filterType, filterReadStatus, searchQuery, selectedPropertyId, dateFrom, dateTo, getNotificationPropertyId]);

  const orderedNotifications = useMemo(
    () => groupNotifications(filteredNotifications).flatMap(({ items }) => items),
    [filteredNotifications]
  );
  const { page: visiblePage, pageCount, rows: visibleNotifications, start, end } = paginateRows(orderedNotifications, page, PAGE_SIZE);
  const groupedNotifications = groupNotifications(visibleNotifications);

  const totalUnread = useMemo(() => notifications?.filter((n) => !n.isRead).length || 0, [notifications]);
  const totalRead = useMemo(() => notifications?.filter((n) => n.isRead).length || 0, [notifications]);

  if (notificationsLoading) {
    return (
      <Box sx={{ p: 5 }}>
        <Stack direction="row" justifyContent="center">
          <CircularWithPath />
        </Stack>
      </Box>
    );
  }

  if (notificationsError) {
    return (
      <Box>
        <NotificationsHeader navigate={navigate} />
        <MainCard>
          <Box sx={{ p: 3, textAlign: 'center' }}>
            <Typography variant="h6" color="error">Error loading notifications</Typography>
            <Typography variant="body2" color="text.secondary" sx={{ mt: 1 }}>
              {notificationsError.message || 'Please try again later'}
            </Typography>
          </Box>
        </MainCard>
      </Box>
    );
  }

  return (
    <Box>
      <NotificationsHeader navigate={navigate} />

      {/* Primary tabs + actions row */}
      <Stack direction="row" alignItems="center" justifyContent="space-between" spacing={2} sx={recordTabsSx}>
        <Tabs
          value={filterReadStatus}
          onChange={(_, v) => setFilterReadStatus(v)}
          variant="scrollable"
          scrollButtons="auto"
          aria-label="Notifications by read status"
          sx={{ minWidth: 0 }}
        >
          <Tab
            label={
              <Stack direction="row" spacing={1} alignItems="center">
                <span>All</span>
                {notifications?.length > 0 && (
                  <Chip label={notifications.length} size="small" sx={{ height: 18, fontSize: 11, fontWeight: 600 }} />
                )}
              </Stack>
            }
            value="all"
          />
          <Tab
            label={
              <Stack direction="row" spacing={1} alignItems="center">
                <span>Unread</span>
                {totalUnread > 0 && (
                  <Chip label={totalUnread} size="small" color="primary" sx={{ height: 18, fontSize: 11, fontWeight: 600 }} />
                )}
              </Stack>
            }
            value="unread"
          />
          <Tab
            label={
              <Stack direction="row" spacing={1} alignItems="center">
                <span>Read</span>
                {totalRead > 0 && (
                  <Chip label={totalRead} size="small" sx={{ height: 18, fontSize: 11, fontWeight: 600, bgcolor: 'action.selected' }} />
                )}
              </Stack>
            }
            value="read"
          />
        </Tabs>

        <Stack direction="row" spacing={1} sx={{ flexShrink: 0, pb: 0.75 }}>
          {totalUnread > 0 && (
            <Button
              variant="outlined"
              size="small"
              startIcon={markingAllAsRead ? <CircularProgress size={12} /> : <CheckOutlined />}
              disabled={markingAllAsRead}
              onClick={handleMarkAllAsRead}
              sx={{ textTransform: 'none', fontWeight: 500 }}
            >
              Mark all read
            </Button>
          )}
        </Stack>
      </Stack>

      <Box
        data-testid="notification-filters"
        sx={{
          mb: 2,
          '& .MuiOutlinedInput-root': filterControlSx,
          '& .MuiAutocomplete-root .MuiOutlinedInput-root.MuiInputBase-sizeSmall': { py: 0.625 }
        }}
      >
        <Box sx={getFilterToolbarGridSx([180, 160, 148, 148])}>
          <TextField
            value={search}
            onChange={(event) => setSearch(event.target.value)}
            placeholder="Search notifications"
            type="search"
            size="small"
            slotProps={{
              htmlInput: { 'aria-label': 'Search notifications' },
              input: { startAdornment: <InputAdornment position="start"><SearchOutlined /></InputAdornment> }
            }}
            sx={filterToolbarSearchSx}
          />
          <PropertySelect width="100%" label={null} placeholder="All properties" />
          <Select
            size="small"
            value={filterType}
            onChange={(event) => setFilterType(event.target.value)}
            inputProps={{ 'aria-label': 'Notification type' }}
            IconComponent={DownOutlined}
          >
            <MenuItem value="all">All types</MenuItem>
            <MenuItem value="rent">Rent</MenuItem>
            <MenuItem value="maintenance">Maintenance</MenuItem>
            <MenuItem value="payment">Payment</MenuItem>
            <MenuItem value="lease">Lease</MenuItem>
            <MenuItem value="message">Message</MenuItem>
          </Select>
          <TextField
            size="small"
            type="date"
            label="From"
            value={dateFrom}
            onChange={(e) => setDateFrom(e.target.value)}
            slotProps={{ inputLabel: { shrink: true } }}
          />
          <TextField
            size="small"
            type="date"
            label="To"
            value={dateTo}
            onChange={(e) => setDateTo(e.target.value)}
            slotProps={{ inputLabel: { shrink: true } }}
          />
        </Box>
        <Stack direction="row" justifyContent="space-between" alignItems="center" sx={{ mt: 1.25 }}>
          <Typography variant="body2" color="text.secondary" aria-live="polite">
            {filteredNotifications.length} of {notifications?.length ?? 0} notifications
          </Typography>
          {hasFilters && <Button size="small" onClick={resetFilters} sx={{ textTransform: 'none' }}>Reset filters</Button>}
        </Stack>
      </Box>

      {/* Notification list */}
      <Box data-testid="notification-list" sx={tableStyles.container}>
        {filteredNotifications.length === 0 ? (
          <Box sx={{ py: 8, textAlign: 'center' }}>
            <BellOutlined style={{ fontSize: 52, color: alpha(theme.palette.text.primary, 0.12) }} />
            <Typography variant="h6" color="text.secondary" sx={{ mt: 2 }}>
              {!notifications?.length ? 'No notifications yet' : 'No notifications match your filters'}
            </Typography>
            <Typography variant="body2" color="text.secondary" sx={{ mt: 0.5 }}>
              {!notifications?.length
                ? "You're all caught up — we'll notify you when something happens."
                : 'Try adjusting your filters to see more.'}
            </Typography>
          </Box>
        ) : (
          groupedNotifications.map((group) => (
            <Box key={group.label}>
              <Box sx={{ ...tableStyles.header, display: 'block' }}>
                <Typography component="h2" sx={tableStyles.heading}>{group.label}</Typography>
              </Box>

              {group.items.map((notification) => {
                const Icon = getNotificationIcon(notification.type);
                const isUnread = !notification.isRead;
                const isMarking = markingAsRead === notification.id;

                return (
                  <Box
                    key={notification.id}
                    onClick={() => handleNotificationClick(notification)}
                    sx={{
                      ...tableStyles.row,
                      display: 'flex',
                      alignItems: 'flex-start',
                      gap: 1.25,
                      py: 0.875,
                      cursor: 'pointer',
                      borderLeft: isUnread ? `3px solid ${theme.palette.primary.main}` : '3px solid transparent',
                      ...(isUnread && {
                        bgcolor: alpha(theme.palette.primary.main, 0.04),
                        '&:hover': { bgcolor: alpha(theme.palette.primary.main, 0.08) }
                      })
                    }}
                  >
                    <Box
                      aria-hidden="true"
                      sx={{
                        display: 'grid',
                        placeItems: 'center',
                        width: 20,
                        height: 20,
                        flexShrink: 0,
                        color: getNotificationIconColor(notification.type),
                        opacity: isUnread ? 1 : 0.7
                      }}
                    >
                      <Icon style={{ fontSize: 16 }} />
                    </Box>

                    <Box sx={{ flex: 1, minWidth: 0 }}>
                      <Stack direction="row" alignItems="baseline" justifyContent="space-between" spacing={1}>
                        <Typography
                          variant="body2"
                          fontWeight={isUnread ? 600 : 500}
                          color={isUnread ? 'text.primary' : 'text.secondary'}
                          noWrap
                        >
                          {notification.title}
                        </Typography>
                        <Typography variant="caption" color="text.disabled" noWrap sx={{ flexShrink: 0 }}>
                          {relativeTime(notification.createdAt)}
                        </Typography>
                      </Stack>
                      <Typography
                        variant="body2"
                        color="text.secondary"
                        sx={{
                          display: '-webkit-box',
                          WebkitLineClamp: 2,
                          WebkitBoxOrient: 'vertical',
                          overflow: 'hidden',
                          lineHeight: 1.4,
                          opacity: isUnread ? 1 : 0.75
                        }}
                      >
                        {notification.message}
                      </Typography>
                    </Box>

                    {isUnread && (
                      <Box sx={{ alignSelf: 'center', flexShrink: 0 }}>
                        {isMarking ? (
                          <CircularProgress size={16} />
                        ) : (
                          <Tooltip title="Mark as read">
                            <IconButton
                              size="small"
                              onClick={(e) => { e.stopPropagation(); handleMarkAsRead(notification.id); }}
                              sx={{ color: 'text.disabled', '&:hover': { color: 'primary.main' } }}
                            >
                              <CheckOutlined style={{ fontSize: 14 }} />
                            </IconButton>
                          </Tooltip>
                        )}
                      </Box>
                    )}
                  </Box>
                );
              })}
            </Box>
          ))
        )}

        {pageCount > 1 && (
          <Stack direction={{ xs: 'column', sm: 'row' }} spacing={1.5} alignItems="center" justifyContent="space-between" sx={{ p: 2 }}>
            <Typography aria-live="polite" sx={{ fontSize: '0.76rem', color: 'text.secondary' }}>
              Showing {start}–{end} of {filteredNotifications.length}
            </Typography>
            <Pagination count={pageCount} page={visiblePage + 1} onChange={(_, value) => setPage(value - 1)} color="primary" shape="rounded" />
          </Stack>
        )}
      </Box>
    </Box>
  );
}

function NotificationsHeader({ navigate }) {
  return (
    <ManagementPageHeader
      title="Notifications"
      titleComponent="h1"
      showBreadcrumbs={false}
      actions={
        <Button
          variant="outlined"
          size="small"
          startIcon={<SettingOutlined />}
          onClick={() => navigate('/landlord/settings?tab=notifications')}
          sx={{ textTransform: 'none', fontWeight: 500 }}
        >
          Settings
        </Button>
      }
    />
  );
}
