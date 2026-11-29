import test from 'node:test';
import assert from 'node:assert/strict';
import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';

const root = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..');
const page = fs.readFileSync(path.join(root, 'pages/landlord/messages.jsx'), 'utf8');
const tenantPage = fs.readFileSync(path.join(root, 'pages/tenant/messages.jsx'), 'utf8');
const rowActions = fs.readFileSync(path.join(root, 'components/conversation/ChatRowActions.jsx'), 'utf8');
const tenantAvatar = fs.readFileSync(path.join(root, 'components/tenant/TenantAvatar.jsx'), 'utf8');
const tenantsDirectory = fs.readFileSync(path.join(root, 'sections/landlord/tenants/TenantsContent.jsx'), 'utf8');
const controller = fs.readFileSync(path.resolve(root, '../../property-peace-api/Controllers/MessageController.cs'), 'utf8');
const row = page.split('const renderConversationItem =')[1]?.split('const snapshotActionButtonSx')[0] ?? '';

test('chat rows are compact with small avatars and keyboard-accessible hover actions', () => {
  assert.match(row, /<TenantAvatar[\s\S]*?size=\{30\}/);
  assert.match(row, /<ChatRowActions[\s\S]*?name=\{tenantName\}/);
  assert.match(rowActions, /const triggerLabel = `Actions for \$\{name\}`/);
  assert.match(row, /focus-within/);
  assert.match(tenantPage, /focus-within/);
  assert.match(row, /<\/ListItemButton>\s*<ChatRowActions/);
  assert.match(tenantPage, /<\/ListItemButton>\s*<ChatRowActions/);
});

test('landlord tenant avatars share the directory style and prefer uploaded photos', () => {
  assert.match(tenantAvatar, /profileImageUrl[\s\S]*ProfileImageUrl[\s\S]*fallbackImageUrl/);
  assert.match(tenantAvatar, /bgcolor: alpha\(theme\.palette\.primary\.main, 0\.1\)/);
  assert.match(tenantAvatar, /theme\.palette\.mode === 'dark' \? theme\.palette\.primary\.light : NAVY/);
  assert.match(tenantsDirectory, /<TenantAvatar tenant=\{tenant\} name=\{fullName\}/);
  assert.match(page, /<TenantAvatar[\s\S]*?imageUrl=\{conversation\?\.tenantProfileImageUrl/);
});

test('both chat lists give the avatar unread badge enough vertical clearance', () => {
  const styles = fs.readFileSync(path.join(root, 'themes/chatStyles.js'), 'utf8');
  assert.match(styles, /chatConversationRowButtonSx = \{\s*py: 1\.25,/);
  for (const role of ['landlord', 'tenant']) {
    const chat = fs.readFileSync(path.join(root, `pages/${role}/messages.jsx`), 'utf8');
    assert.match(chat, /<ListItemButton\b[\s\S]*?sx=\{chatConversationRowButtonSx\}\s*>\s*<ListItemAvatar\b[^>]*>\s*<Badge badgeContent=\{hasUnread/);
  }
});

test('the landlord row opens a menu below its own action button', () => {
  assert.match(row, /<ChatRowActions[^>]*variant="menu"/);
  assert.match(rowActions, /aria-haspopup="menu"/);
  assert.match(rowActions, /setMenuAnchor\(event.currentTarget\)/);
  assert.match(rowActions, /<Menu\s+anchorEl=\{menuAnchor\}/);
  assert.match(rowActions, /anchorOrigin=\{\{ vertical: 'bottom', horizontal: 'right' \}\}/);
  assert.match(rowActions, /transformOrigin=\{\{ vertical: 'top', horizontal: 'right' \}\}/);
  assert.match(rowActions, /<MenuItem[\s\S]*?closeMenu\(\);\s*onSelect\(\);/);
});

test('row actions target their own conversation and archive is available only in the landlord inbox', () => {
  assert.match(rowActions, /label: 'Mark as unread',\s*description: '[^']+',\s*icon: 'messages'/);
  assert.match(rowActions, /variant = 'drawer'/);
  assert.match(rowActions, /<ActionsDrawer[^>]*iconOnly/);
  assert.doesNotMatch(tenantPage, /<ChatRowActions[^>]*variant="menu"/);
  assert.match(row, /onMarkUnread=\{\(\) => handleRowMarkUnread\(conversation\.id\)\}/);
  assert.match(tenantPage, /onMarkUnread=\{\(\) => handleMarkUnread\(conversation\.id\)\}/);
  assert.match(row, /onArchive=\{conversation\.isArchived \? undefined : \(\) => handleRowArchive\(conversation\.id\)\}/);
  assert.doesNotMatch(tenantPage, /onArchive=/);
  assert.match(page, /archiveConversation\(conversationId, true\)/);
  assert.match(page, /conversation\/\$\{conversationId\}\/unread/);
});

test('mark unread endpoint is scoped to the current participant and marks only that reader unread', () => {
  assert.match(controller, /HttpPost\("conversation\/\{conversationId\}\/unread"\)/);
  assert.match(controller, /IsConversationInActiveOrganizationAsync\(conversationId/);
  assert.match(controller, /message\.SenderId != userId/);
  assert.match(controller, /receipt\.UserId == userId/);
  assert.match(controller, /watermark\.UserId == userId/);
});
