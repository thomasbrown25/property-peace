import test from 'node:test';
import assert from 'node:assert/strict';
import { readFile } from 'node:fs/promises';
import {
  getConversationId,
  getConversationTitle,
  getConversationSidebarTitle,
  getCollapsedConversations,
  getGeneralConversations,
  getPropertyConversations,
  getWorkspaceConversations
} from './propertySidebarConversations.js';

test('returns active property conversations in most-recent order', () => {
  const conversations = [
    { id: 1, propertyId: 8, title: 'Older', updatedAt: '2026-01-02T10:00:00Z' },
    { id: 2, propertyId: 9, title: 'Other property', updatedAt: '2026-01-04T10:00:00Z' },
    { id: 3, propertyId: 8, title: 'Archived', isArchived: true, updatedAt: '2026-01-05T10:00:00Z' },
    { id: 5, title: 'General chat', updatedAt: '2026-01-06T10:00:00Z' },
    { Id: 4, PropertyId: 8, Title: 'Newest', UpdatedAt: '2026-01-03T10:00:00Z' }
  ];

  assert.deepEqual(getPropertyConversations(conversations, '8').map(getConversationId), [4, 1]);
});

test('provides a stable conversation title fallback', () => {
  assert.equal(getConversationTitle({ Title: 'Wren chat' }), 'Wren chat');
  assert.equal(getConversationTitle({}), 'Untitled conversation');
});

test('formats every sidebar title with one stable chat suffix', () => {
  assert.deepEqual(getConversationSidebarTitle({ id: 85, title: 'Portfolio summary' }), {
    title: 'Portfolio summary',
    suffix: '· chat 85',
    fullTitle: 'Portfolio summary · chat 85'
  });
  assert.deepEqual(getConversationSidebarTitle({ Id: 86, Title: 'Portfolio summary · chat 86' }), {
    title: 'Portfolio summary',
    suffix: '· chat 86',
    fullTitle: 'Portfolio summary · chat 86'
  });
  assert.deepEqual(getConversationSidebarTitle({ id: 86, title: 'Portfolio summary · chat 86 · chat 86' }), {
    title: 'Portfolio summary',
    suffix: '· chat 86',
    fullTitle: 'Portfolio summary · chat 86'
  });
  assert.deepEqual(getConversationSidebarTitle({ id: 87, title: '   · chat 87' }), {
    title: 'Untitled conversation',
    suffix: '· chat 87',
    fullTitle: 'Untitled conversation · chat 87'
  });
});

test('keeps a long sidebar title available in its tooltip while its chat suffix remains visible', async () => {
  const longTitle = 'A very long conversation title that needs to be shortened in the sidebar without hiding its identity';
  assert.equal(
    getConversationSidebarTitle({ id: 91, title: longTitle }).fullTitle,
    `${longTitle} · chat 91`
  );

  const sidebar = await readFile(new URL('../layout/Dashboard/LandlordSidebar.jsx', import.meta.url), 'utf8');
  assert.match(sidebar, /conversationTitleTextSx[\s\S]*textOverflow: 'ellipsis'/);
  assert.match(sidebar, /conversationTitleSuffixSx[\s\S]*flexShrink: 0/);
  assert.match(sidebar, /primaryTypographyProps=\{\{ fontSize: 13, fontWeight: 400, title: fullTitle/);
});

test('returns active general conversations in most-recent order', () => {
  const conversations = [
    { id: 1, title: 'Older', updatedAt: '2026-01-02T10:00:00Z' },
    { id: 2, propertyId: 9, title: 'Property chat', updatedAt: '2026-01-05T10:00:00Z' },
    { id: 3, title: 'Archived', isArchived: true, updatedAt: '2026-01-06T10:00:00Z' },
    { Id: 4, PropertyId: null, Title: 'Newest', UpdatedAt: '2026-01-04T10:00:00Z' }
  ];

  assert.deepEqual(getGeneralConversations(conversations).map(getConversationId), [4, 1]);
  assert.deepEqual(getWorkspaceConversations(conversations).map(getConversationId), [2, 4, 1]);
});

test('keeps the selected chat visible without disturbing collapsed newest-first order', () => {
  const conversations = [5, 4, 3, 2, 1].map((id) => ({ id, updatedAt: `2026-01-0${id}T10:00:00Z` }));

  assert.deepEqual(getCollapsedConversations(conversations, 3, 2).map(getConversationId), [5, 4, 2]);
  assert.deepEqual(getCollapsedConversations(conversations, 3, 5).map(getConversationId), [5, 4, 3]);
});
