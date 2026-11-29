import { useCallback, useEffect, useRef, useState } from 'react';
import PropTypes from 'prop-types';
import { BellOutlined } from '@ant-design/icons';
import { Link, useNavigate } from 'react-router-dom';
import axiosServices from 'utils/axios';
import { openSnackbar } from 'api/snackbar';

// material-ui
import { useMediaQuery } from '@mui/material';
import { Avatar } from '@mui/material';
import { Badge } from '@mui/material';
import { ClickAwayListener } from '@mui/material';
import { List } from '@mui/material';
import { ListItem } from '@mui/material';
import { ListItemButton } from '@mui/material';
import { ListItemAvatar } from '@mui/material';
import { ListItemIcon } from '@mui/material';
import { ListItemText } from '@mui/material';
import { Paper } from '@mui/material';
import { Popper } from '@mui/material';
import { Tooltip } from '@mui/material';
import { Typography } from '@mui/material';
import { Box } from '@mui/material';
import { Button } from '@mui/material';

// project imports
import MainCard from 'components/MainCard';
import IconButton from 'components/@extended/IconButton';
import Transitions from 'components/@extended/Transitions';
import useFetchNotifications, { useFetchUnreadCount } from 'hooks/useFetchNotifications';
import { formatRelativeTime } from 'utils/formatters';
import useIsAdmin from 'hooks/useIsAdmin';
import useAuth from 'hooks/useAuth';
import { getUnreadRecentNotificationIds, SIDEBAR_NOTIFICATION_PREVIEW_LIMIT } from './notificationDropdown.mjs';

// assets
import AppIcon from 'components/AppIcon';
import GiftOutlined from '@ant-design/icons/GiftOutlined';
import MessageOutlined from '@ant-design/icons/MessageOutlined';
import SettingOutlined from '@ant-design/icons/SettingOutlined';

// sx styles
const avatarSX = {
  width: 36,
  height: 36,
  fontSize: '1rem'
};

const actionSX = {
  mt: '6px',
  ml: 1,
  top: 'auto',
  right: 'auto',
  alignSelf: 'flex-start',

  transform: 'none'
};

// ==============================|| HEADER CONTENT - NOTIFICATION ||============================== //

export default function Notification() {
  const { unreadCount, refetch } = useFetchUnreadCount();
  return <NotificationDropdown unreadCountFromAPI={unreadCount} refetchUnreadCount={refetch} />;
}

export function NotificationDropdown({ sidebar, unreadCountFromAPI = 0, refetchUnreadCount }) {
  const downMD = useMediaQuery((theme) => theme.breakpoints.down('md'));
  const navigate = useNavigate();
  const auth = useAuth();
  const isAdmin = useIsAdmin();
  const { notifications, unreadCount: unreadCountFromList, notificationsLoading, notificationsError, refetch } = useFetchNotifications();
  
  
  // Get user roles to determine base path
  const userRoles = Array.isArray(auth?.user?.Roles) 
    ? auth.user.Roles 
    : Array.isArray(auth?.user?.roles) 
    ? auth.user.roles 
    : [];
  
  // Normalize roles to lowercase for case-insensitive comparison
  const normalizedRoles = userRoles.map(r => String(r).toLowerCase().trim());
  const hasTenantRole = normalizedRoles.includes('tenant');
  
  // Determine base path based on user role (priority: Admin > Tenant > Landlord)
  const basePath = sidebar ? '/landlord' : isAdmin ? '/admin' : hasTenantRole ? '/tenant' : '/landlord';

  const anchorRef = useRef(null);
  const pendingReadIds = useRef(new Set());
  const [open, setOpen] = useState(false);
  const [preview, setPreview] = useState(null);
  const previewLimit = sidebar ? SIDEBAR_NOTIFICATION_PREVIEW_LIMIT : 5;
  const notificationsPath = sidebar?.to || `${basePath}/notifications`;
  const popupId = sidebar ? 'sidebar-notification-preview' : 'header-notification-preview';
  const focusPreview = useCallback((node) => node?.focus({ preventScroll: true }), []);

  const recentNotifications = preview?.map((item) => notifications.find(({ id }) => id === item.id) ?? item) ?? [];

  const markRecentNotificationsAsRead = useCallback(async (items) => {
    const pending = pendingReadIds.current;
    const notificationIds = getUnreadRecentNotificationIds(items, items.length).filter((id) => !pending.has(id));
    if (notificationIds.length === 0) return;
    notificationIds.forEach((id) => pending.add(id));

    const results = await Promise.allSettled(
      notificationIds.map((notificationId) => axiosServices.post(`/api/notifications/mark-read/${notificationId}`))
    );

    if (results.some((result) => result.status === 'rejected')) {
      openSnackbar({ open: true, message: 'Unable to mark recent notifications as read.', variant: 'alert', alert: { color: 'error' } });
    }

    await Promise.allSettled([refetch(), refetchUnreadCount?.()]);
    notificationIds.forEach((id) => pending.delete(id));
  }, [refetch, refetchUnreadCount]);

  useEffect(() => {
    if (!open || preview !== null || (notificationsLoading && notifications.length === 0)) return;

    // Keep the rows and the read requests scoped to the same opening.
    const items = notifications.slice(0, previewLimit);
    setPreview(items);
    void markRecentNotificationsAsRead(items);
  }, [open, preview, notificationsLoading, notifications, previewLimit, markRecentNotificationsAsRead]);

  const handleToggle = () => {
    if (open) {
      setOpen(false);
      return;
    }

    setPreview(null);
    setOpen(true);
  };

  const handleMarkAllRead = async () => {
    if (unreadCount === 0) return;
    try {
      await axiosServices.post('/api/notifications/mark-all-read');
      await refetch();
    } catch (error) {
      openSnackbar({ open: true, message: 'Unable to mark notifications as read.', variant: 'alert', alert: { color: 'error' } });
    }
  };

  const handleClose = (event) => {
    if (anchorRef.current && anchorRef.current.contains(event.target)) {
      return;
    }
    setOpen(false);
  };

  const handleEscape = (event) => {
    if (event.key !== 'Escape' || !open) return;
    event.stopPropagation();
    setOpen(false);
    anchorRef.current?.focus();
  };

  const handleViewAll = () => {
    setOpen(false);
    sidebar?.onNavigate?.();
  };

  const handleNotificationClick = async (notification) => {
    setOpen(false);
    sidebar?.onNavigate?.();
    
    // Mark as read when clicked
    if (!sidebar && !notification.isRead && !pendingReadIds.current.has(notification.id)) {
      try {
        await axiosServices.post(`/api/notifications/mark-read/${notification.id}`);
        await refetch(); // Refresh notifications
      } catch (error) {
        console.error('Error marking notification as read:', error);
      }
    }

    // Navigate based on notification type and user role
    if (!sidebar && hasTenantRole) {
      // Tenant-specific routes
      switch (notification.type) {
        case 'rent':
        case 'payment':
          navigate('/tenant/payments');
          break;
        case 'maintenance':
          if (notification.relatedId) {
            navigate(`/tenant/maintenance/${notification.relatedId}`);
          } else {
            navigate('/tenant/maintenance');
          }
          break;
        case 'lease':
          navigate('/tenant/lease');
          break;
        case 'message':
          navigate(notification.relatedId
            ? `/tenant/chat?conversationId=${encodeURIComponent(notification.relatedId)}`
            : '/tenant/chat');
          break;
        case 'application':
          navigate('/tenant/applications');
          break;
        case 'tenantInvite':
          navigate('/tenant/invite-accept');
          break;
        default:
          navigate('/tenant/notifications');
          break;
      }
    } else {
      // Landlord/Admin routes
      switch (notification.type) {
        case 'rent':
        case 'payment':
          navigate(`${basePath}/leases`);
          break;
        case 'maintenance':
          if (notification.relatedId) {
            navigate(`${basePath}/maintenance/${notification.relatedId}`);
          }
          break;
        case 'lease':
          if (notification.relatedId) {
            navigate(`${basePath}/leases/${notification.relatedId}`);
          }
          break;
        case 'rentPaymentSetupReminder':
          if (notification.relatedId) {
            navigate(`${basePath}/property/${notification.relatedId}`);
          }
          break;

        case 'support':
          if (!sidebar && isAdmin) {
            navigate(`/admin/messages?tab=support${notification.relatedId ? `&ticket=${notification.relatedId}` : ''}`);
          } else {
            navigate(`/landlord/support/ticket${notification.relatedId ? `?ticket=${notification.relatedId}` : ''}`);
          }
          break;
        default:
          // For unknown types, go to notifications page
          navigate(`${basePath}/notifications`);
          break;
      }
    }
  };

  // Calculate unread count from notifications array (most reliable)
  const calculatedUnreadCount = notifications?.filter((n) => !n.isRead)?.length || 0;
  
  // Prioritize calculated count from notifications array, fallback to API values
  // This ensures accuracy even if API count endpoint has issues
  const unreadCount = calculatedUnreadCount > 0 
    ? calculatedUnreadCount 
    : (unreadCountFromList || unreadCountFromAPI || 0);
  const compactRowSx = { width: '100%', minHeight: sidebar?.rowSx?.minHeight, px: 2, py: 0 };

  return (
    <Box sx={sidebar ? undefined : { flexShrink: 0, ml: 0.75 }}>
      {sidebar ? (
        <ListItemButton
          component="button"
          type="button"
          ref={anchorRef}
          selected={sidebar.active || open}
          aria-current={sidebar.active ? 'page' : undefined}
          aria-label={unreadCount > 0 ? `Notifications, ${unreadCount} unread` : undefined}
          aria-controls={open ? popupId : undefined}
          aria-expanded={open}
          aria-haspopup="dialog"
          onClick={handleToggle}
          onKeyDown={handleEscape}
          sx={{ ...sidebar.rowSx, width: (theme) => `calc(100% - ${theme.spacing(2.5)})` }}
        >
          <ListItemIcon sx={{ minWidth: 36, color: 'inherit', justifyContent: 'center' }}>
            <Badge badgeContent={unreadCount} color="primary" max={99} aria-hidden="true">
              <BellOutlined style={{ fontSize: 18 }} />
            </Badge>
          </ListItemIcon>
          <ListItemText primary="Notifications" sx={{ my: 0 }} primaryTypographyProps={{ fontSize: 14, fontWeight: sidebar.active || open ? 600 : 400 }} />
        </ListItemButton>
      ) : (
        <IconButton
          color="secondary"
          variant="light"
          sx={(theme) => ({
            color: theme.palette.mode === 'dark' ? 'common.white' : 'text.primary',
            bgcolor: open ? (theme.palette.mode === 'dark' ? 'rgba(255, 255, 255, 0.1)' : 'action.selected') : 'transparent',
            transition: theme.transitions.create(['background-color', 'box-shadow'], {
              duration: theme.transitions.duration.shorter
            }),
            '&:hover': {
              bgcolor: theme.palette.mode === 'dark' ? 'rgba(255, 255, 255, 0.1)' : 'action.hover',
              boxShadow: 'none'
            },
            ...theme.applyStyles('dark', { bgcolor: open ? 'rgba(255, 255, 255, 0.1)' : 'transparent' })
          })}
          aria-label="open notifications"
          ref={anchorRef}
          aria-controls={open ? popupId : undefined}
          aria-expanded={open}
          onClick={handleToggle}
        >
          <Badge badgeContent={unreadCount > 0 ? unreadCount : null} color="primary" max={99}>
            <AppIcon name="notification" />
          </Badge>
        </IconButton>
      )}
      <Popper
        placement={downMD ? 'bottom' : 'bottom-end'}
        open={open}
        anchorEl={anchorRef.current}
        role={undefined}
        transition
        disablePortal
        popperOptions={{ modifiers: [{ name: 'offset', options: { offset: [downMD ? -5 : 0, 9] } }] }}
        {...sidebar?.popperProps}
      >
        {({ TransitionProps }) => (
          <Transitions type="grow" position={downMD ? 'top' : 'top-right'} in={open} {...TransitionProps}>
            <Paper
              id={popupId}
              role={sidebar ? 'dialog' : undefined}
              aria-label={sidebar ? 'Recent notifications' : undefined}
              tabIndex={sidebar ? -1 : undefined}
              ref={sidebar && open ? focusPreview : undefined}
              onKeyDown={sidebar ? handleEscape : undefined}
              sx={(theme) => ({
                boxShadow: theme.customShadows.z1,
                ...(sidebar
                  ? { width: 320, maxHeight: 'calc(100dvh - 16px)', overflowY: 'auto' }
                  : { width: '100%', minWidth: 285, maxWidth: { xs: 285, md: 420 } })
              })}
            >
              <ClickAwayListener onClickAway={handleClose}>
                <MainCard
                  title="Notifications"
                  sx={sidebar ? { '& > .MuiCardHeader-root': { ...compactRowSx, boxSizing: 'border-box' } } : undefined}
                  secondary={
                    !sidebar && unreadCount > 0 ? (
                      <Button size="small" color="primary" onClick={handleMarkAllRead} sx={{ textTransform: 'none' }}>
                        Mark all as read
                      </Button>
                    ) : null
                  }
                  elevation={0}
                  border={false}
                  content={false}
                >
                  <List
                    component="nav"
                    sx={{
                      p: 0,
                      ...(!sidebar && {
                        '& .MuiListItemButton-root': {
                          py: 0.5,
                          px: 2,
                          '&.Mui-selected': { bgcolor: 'grey.50', color: 'text.primary' },
                          '&:hover': { bgcolor: 'transparent' },
                          '& .MuiAvatar-root': avatarSX,
                          '& .MuiListItemSecondaryAction-root': { ...actionSX, position: 'relative' }
                        }
                      })
                    }}
                  >
                    {recentNotifications.length === 0 ? (
                      <ListItem>
                        <ListItemText
                          primary={
                            <Typography role="status" variant="body2" color="text.secondary" sx={{ textAlign: 'center', py: 2 }}>
                              {preview === null && !notificationsError
                                ? 'Loading notifications…'
                                : notificationsError ? 'Could not load notifications' : 'No notifications'}
                            </Typography>
                          }
                        />
                      </ListItem>
                    ) : (
                      recentNotifications.map((notification, index) => sidebar ? (
                        <ListItemButton
                          key={notification.id}
                          component="button"
                          type="button"
                          divider={index < recentNotifications.length - 1}
                          selected={!notification.isRead}
                          onClick={() => handleNotificationClick(notification)}
                          sx={{ ...compactRowSx, gap: 1.25 }}
                        >
                          <AppIcon name="notification" size={16} />
                          <Typography
                            component="span"
                            variant="body2"
                            noWrap
                            title={notification.title}
                            sx={{ fontSize: 14, fontWeight: notification.isRead ? 400 : 600 }}
                          >
                            {notification.title}
                          </Typography>
                        </ListItemButton>
                      ) : (
                        <ListItem
                          key={notification.id}
                          component={ListItemButton}
                          divider={index < recentNotifications.length - 1}
                          selected={!notification.isRead}
                          secondaryAction={
                            <Typography variant="caption" noWrap>
                              {formatRelativeTime(notification.createdAt)}
                            </Typography>
                          }
                          onClick={() => handleNotificationClick(notification)}
                        >
                          <ListItemAvatar>
                            <Avatar
                              sx={{
                                color: notification.isRead ? 'text.secondary' : 'primary.main',
                                bgcolor: notification.isRead ? 'grey.200' : 'primary.lighter'
                              }}
                            >
                              <AppIcon name="notification" />
                            </Avatar>
                          </ListItemAvatar>
                          <ListItemText
                            primary={
                              <Typography variant="h6" sx={{ fontWeight: notification.isRead ? 'normal' : 'bold' }}>
                                {notification.title}
                              </Typography>
                            }
                            secondary={
                              <Typography variant="body2" color="text.secondary" sx={{ overflow: 'hidden', textOverflow: 'ellipsis' }}>
                                {notification.message}
                              </Typography>
                            }
                          />
                        </ListItem>
                      ))
                    )}
                    <ListItemButton component={Link} to={notificationsPath} onClick={handleViewAll} sx={sidebar ? { ...compactRowSx, textAlign: 'center' } : { textAlign: 'center', py: '12px !important' }}>
                      <ListItemText
                        sx={sidebar ? { my: 0 } : undefined}
                        primary={
                          <Typography variant={sidebar ? 'body2' : 'h6'} color="primary" sx={sidebar ? { fontSize: 14 } : undefined}>
                            View all
                          </Typography>
                        }
                      />
                    </ListItemButton>
                  </List>
                </MainCard>
              </ClickAwayListener>
            </Paper>
          </Transitions>
        )}
      </Popper>
    </Box>
  );
}

NotificationDropdown.propTypes = {
  sidebar: PropTypes.shape({
    to: PropTypes.string.isRequired,
    active: PropTypes.bool,
    rowSx: PropTypes.object,
    onNavigate: PropTypes.func,
    popperProps: PropTypes.object
  }),
  unreadCountFromAPI: PropTypes.number,
  refetchUnreadCount: PropTypes.func
};
