export const SIDEBAR_NOTIFICATION_PREVIEW_LIMIT = 4;

export function getUnreadRecentNotificationIds(notifications = [], limit = 5) {
  return notifications
    .slice(0, limit)
    .filter((notification) => notification.isRead === false)
    .map((notification) => notification.id);
}
