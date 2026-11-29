import assert from 'node:assert/strict';
import fs from 'node:fs';
import test from 'node:test';

import { getUnreadRecentNotificationIds, SIDEBAR_NOTIFICATION_PREVIEW_LIMIT } from '../layout/Dashboard/Header/HeaderContent/notificationDropdown.mjs';

const notification = (id, isRead) => ({ id, isRead });

test('selects only unread notifications among the latest five dropdown items', () => {
  const notifications = [
    notification(1, false),
    notification(2, true),
    notification(3, false),
    notification(4, false),
    notification(5, true),
    notification(6, false)
  ];

  assert.deepEqual(getUnreadRecentNotificationIds(notifications), [1, 3, 4]);
});

test('handles an empty or missing notification list', () => {
  assert.deepEqual(getUnreadRecentNotificationIds([]), []);
  assert.deepEqual(getUnreadRecentNotificationIds(), []);
});

test('the landlord preview marks unread items within the first four, leaving older items unread', () => {
  const notifications = [notification(1, false), notification(2, true), notification(3, false), notification(4, false), notification(5, false)];
  assert.equal(SIDEBAR_NOTIFICATION_PREVIEW_LIMIT, 4);
  assert.deepEqual(getUnreadRecentNotificationIds(notifications, SIDEBAR_NOTIFICATION_PREVIEW_LIMIT), [1, 3, 4]);
});

test('opening the dropdown displays and marks the same preview snapshot', () => {
  const source = fs.readFileSync(
    new URL('../layout/Dashboard/Header/HeaderContent/Notification.jsx', import.meta.url),
    'utf8'
  );

  assert.match(source, /if \(open\) \{[\s\S]*setOpen\(false\);[\s\S]*return;[\s\S]*\}/);
  assert.match(source, /if \(!open \|\| preview !== null \|\| \(notificationsLoading && notifications\.length === 0\)\) return/);
  assert.match(source, /const items = notifications\.slice\(0, previewLimit\);\s*setPreview\(items\);\s*void markRecentNotificationsAsRead\(items\)/);
  assert.match(source, /recentNotifications = preview\?\.map/);
  assert.match(source, /getUnreadRecentNotificationIds\(items, items\.length\)/);
  assert.match(source, /Promise\.allSettled\([\s\S]*mark-read\/\$\{notificationId\}/);
  assert.match(source, /<ListItemButton component=\{Link\} to=\{notificationsPath\}[^>]*>[\s\S]*?View all/);
});

test('the top-nav bell does not link obsolete payment approval requests', () => {
  const source = fs.readFileSync(
    new URL('../layout/Dashboard/Header/HeaderContent/Notification.jsx', import.meta.url),
    'utf8'
  );

  assert.doesNotMatch(source, /admin\/rent-payment-access/);
});

test('the sidebar preview header and title-only rows match the navigation trigger height', () => {
  const source = fs.readFileSync(
    new URL('../layout/Dashboard/Header/HeaderContent/Notification.jsx', import.meta.url),
    'utf8'
  );
  const compactRows = source.match(/recentNotifications\.map\(\(notification, index\) => sidebar \? \(([\s\S]*?)\) : \(/)?.[1];
  assert.ok(compactRows);
  assert.match(compactRows, /sx=\{\{ \.\.\.compactRowSx/);
  assert.match(source, /minHeight: sidebar\?\.rowSx\?\.minHeight, px: 2, py: 0/);
  assert.match(source, /sx=\{sidebar \? \{ '& > \.MuiCardHeader-root': \{ \.\.\.compactRowSx/);
  assert.match(compactRows, /noWrap[\s\S]*?\{notification\.title\}/);
  assert.doesNotMatch(compactRows, /notification\.(?:message|createdAt)|secondaryAction/);
});
