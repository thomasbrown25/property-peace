import assert from 'node:assert/strict';
import test from 'node:test';

import {
  getWrenNewChatGreeting,
  normalizeWrenConversationList,
  sortWrenConversationsMostRecentFirst
} from './wrenConversations.js';

test('greets the user by their first name across supported profile formats', () => {
  for (const user of [{ firstname: ' Thomas ' }, { firstName: 'Thomas' }, { FirstName: 'Thomas' }]) {
    assert.equal(getWrenNewChatGreeting(user), 'Hey Thomas, how can I help today?');
  }
});

test('uses a greeting without a name when the profile has no first name', () => {
  assert.equal(getWrenNewChatGreeting({ firstname: '  ', email: 'landlord@example.test' }), 'Hey, how can I help today?');
  assert.equal(getWrenNewChatGreeting(null), 'Hey, how can I help today?');
});

test('sorts Wren conversations by latest activity with the most recent first', () => {
  const conversations = [
    { id: 1, updatedAt: '2026-08-30T12:00:00Z' },
    { id: 2, updatedAt: '2026-09-02T09:30:00Z' },
    { id: 3, updatedAt: '2026-09-01T18:00:00Z' }
  ];

  assert.deepEqual(sortWrenConversationsMostRecentFirst(conversations).map(({ id }) => id), [2, 3, 1]);
});

test('supports API casing and falls back to creation time when updated time is absent or invalid', () => {
  const conversations = [
    { Id: 10, UpdatedAt: 'not-a-date', CreatedAt: '2026-09-01T10:00:00Z' },
    { Id: 11, CreatedAt: '2026-09-02T10:00:00Z' },
    { Id: 12, UpdatedAt: '2026-09-03T10:00:00Z', CreatedAt: '2026-08-01T10:00:00Z' }
  ];

  assert.deepEqual(sortWrenConversationsMostRecentFirst(conversations).map(({ Id }) => Id), [12, 11, 10]);
});

test('uses the newest id as a deterministic tie-breaker and does not mutate the source list', () => {
  const conversations = [
    { id: 20, updatedAt: '2026-09-02T09:30:00Z' },
    { id: 22, updatedAt: '2026-09-02T09:30:00Z' },
    { id: 21, updatedAt: '2026-09-02T09:30:00Z' }
  ];
  const originalOrder = conversations.map(({ id }) => id);

  assert.deepEqual(sortWrenConversationsMostRecentFirst(conversations).map(({ id }) => id), [22, 21, 20]);
  assert.deepEqual(conversations.map(({ id }) => id), originalOrder);
});

test('keeps one conversation when optimistic and fetched values use different id casing or types', () => {
  const conversations = [
    { id: 42, title: 'Rent status', updatedAt: '2026-12-05T14:10:00Z' },
    { Id: '42', Title: 'Rent status', UpdatedAt: '2026-12-05T14:09:00Z' },
    { id: 41, title: 'Portfolio summary', updatedAt: '2026-12-05T14:08:00Z' }
  ];

  assert.deepEqual(normalizeWrenConversationList(conversations).map((item) => item.id ?? item.Id), [42, 41]);
});
