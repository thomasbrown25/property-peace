import test from 'node:test';
import assert from 'node:assert/strict';
import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { iconsaxIcons } from '@property-peace/shared/iconsax-icons';
import { isSingleFamilyPropertyType } from '../utils/propertyType.js';

const root = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..');
const page = fs.readFileSync(path.join(root, 'pages/landlord/messages.jsx'), 'utf8');
const apiRoot = path.resolve(root, '../../property-peace-api');
const dto = fs.readFileSync(path.join(apiRoot, 'Dtos/Tenant/LoadTenantDto.cs'), 'utf8');
const mapper = fs.readFileSync(path.join(apiRoot, 'AutoMapperProfile.cs'), 'utf8');

test('landlord and tenant chat send buttons use the branded icon and a transparent background', () => {
  const styles = fs.readFileSync(path.join(root, 'themes/chatStyles.js'), 'utf8');
  const sendStyle = styles.split('export const chatSendButtonSx = {')[1]?.split('\n};')[0] ?? '';
  assert.match(sendStyle, /bgcolor: 'transparent'/);
  assert.match(sendStyle, /'&:hover': \{ bgcolor: 'transparent'/);
  assert.match(sendStyle, /'&\.Mui-disabled': \{ bgcolor: 'transparent'/);

  for (const [file, expectedCount] of [['landlord/messages', 2], ['tenant/messages', 1], ['tenant/TenantNewChat', 1]]) {
    const source = fs.readFileSync(path.join(root, `pages/${file}.jsx`), 'utf8');
    const buttons = [...source.matchAll(/<IconButton\b(?:(?!<\/IconButton>)[\s\S])*?<\/IconButton>/g)]
      .filter(([button]) => /aria-label="Send (?:first )?message"/.test(button));
    assert.equal(buttons.length, expectedCount, file);
    for (const [button] of buttons) {
      assert.match(button, /sx=\{(?:\{ \.\.\.)?chatSendButtonSx\b/);
      assert.match(button, /<AppIcon\s+name="send"/);
    }
  }
});

test('landlord composers match bubble text size and fill the icon when the draft can be sent', () => {
  assert.match(page, /messageFontSize = theme\.typography\.body2\.fontSize/);
  assert.equal([...page.matchAll(/fontSize: messageFontSize/g)].length, 2);
  for (const ready of ['canSendFirstMessage', 'canSendMessage']) {
    assert.match(page, new RegExp(`disabled=\\{!${ready}\\}[\\s\\S]*?variant=\\{${ready} \\? 'bold' : 'linear'\\}`));
  }
  assert.equal(iconsaxIcons.send.bold.paths[0].fill, 'currentColor');
});

test('the conversation header and both tenant snapshots omit the unit for single-family properties', () => {
  for (const type of ['singleFamily', 'SingleFamily', 'single-family']) assert.equal(isSingleFamilyPropertyType(type), true);
  for (const type of ['multiUnit', 'condominium', undefined]) assert.equal(isSingleFamilyPropertyType(type), false);
  assert.match(page, /snapshotPropertyLabel = isSingleFamilyConversationProperty \? 'Property' : 'Property \/ unit'/);
  assert.match(page, /!isSingleFamilyConversationProperty && formatUnitLabel\(activeUnitName\)/);
  assert.match(page, /const locationParts = \[\s*streetAddress,\s*!isSingleFamilyConversationProperty && formatUnitLabel\(unitName\)/);
  assert.equal([...page.matchAll(/\{snapshotPropertyLabel\}/g)].length, 2);
});

test('new Chat opens a recipient dropdown with the specified prompt and scrollable four-row preview', () => {
  assert.match(page, /Enter tenant name, email or lease/);
  assert.match(page, /id="tenant-recipient-options"[\s\S]*?maxHeight: 280[\s\S]*?overflowY: 'auto'[\s\S]*?scrollbarWidth: 'none'/);
  assert.match(page, /id="tenant-recipient-options"[\s\S]*?<TenantAvatar tenant=\{tenant\} name=\{name\}/);
  assert.match(page, /No active lease/);
  assert.match(page, /You’re starting a new conversation/);
  assert.match(page, /Type your first message below\./);
});

test('the dashboard Send message shortcut opens the existing composer and consumes the request', () => {
  const actions = fs.readFileSync(path.join(root, 'sections/landlord/dashboard/OwnerQuickActions.jsx'), 'utf8');
  assert.match(actions, /label: 'Send message'[^\n]*to: '\/landlord\/chat\?compose=new'/);
  assert.match(page, /searchParams\.get\('compose'\) === 'new'/);
  assert.match(page, /if \(composeRequested\) \{\s*openNewMessage\(\);[\s\S]*?nextParams\.delete\('compose'\);[\s\S]*?replace: true/);
  assert.match(page, /aria-label="New message"[\s\S]*?onClick=\{openNewMessage\}/);
});

test('tenant selection checks unarchived direct conversations and new sends never revive archived threads', () => {
  assert.match(page, /includeArchived=false/);
  assert.match(page, /!conv\.isArchived && !conv\.isGroupChat/);
  assert.match(page, /handleSelectConversation\(existing\)/);
  assert.match(page, /ForceNewConversation: true/);
  assert.match(page, /if \(!tenant \|\| !content \|\| startingConversation\) return/);
  assert.match(page, /setConversationDraft\(conversationId, content\)/);
});

test('recipient lease subtitle is based on a genuinely current lease, not a historical first lease', () => {
  assert.match(dto, /ActiveLeaseId/);
  assert.match(mapper, /dest\.ActiveLeaseId[\s\S]*?!tl\.Lease\.IsDeleted && tl\.Lease\.IsActive/);
  assert.match(mapper, /tl\.Lease\.EndDate == null \|\| tl\.Lease\.EndDate >= DateTime\.UtcNow/);
  assert.match(page, /const isSingleFamily = isSingleFamilyPropertyType\([\s\S]*?tenant\.propertyType[\s\S]*?\);\s*const propertyLine = tenant\.activeLeaseId\s*\? \[propertyName, !isSingleFamily && formatUnitLabel\(tenant\.unitName\)\]/);
});
