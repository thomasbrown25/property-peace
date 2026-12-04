import assert from 'node:assert/strict';
import test from 'node:test';

import { presentPersistedWrenUserMessage } from './wrenHistoryPresentation.js';

test('replaces a user-only redaction marker question with natural privacy wording', () => {
  assert.equal(presentPersistedWrenUserMessage('user', '[PERSON]?'), 'Name hidden for privacy.');
  assert.equal(presentPersistedWrenUserMessage('user', '[ADDRESS]?'), 'Address hidden for privacy.');
});

test('keeps readable user-question context around an embedded redaction marker', () => {
  assert.equal(
    presentPersistedWrenUserMessage('user', 'How much rent is overdue for [PERSON]?'),
    'How much rent is overdue for (name hidden for privacy)?'
  );
});

test('does not change assistant messages or ordinary user messages', () => {
  assert.equal(presentPersistedWrenUserMessage('assistant', '[PERSON]?'), '[PERSON]?');
  assert.equal(presentPersistedWrenUserMessage('user', 'Can you contact Taylor?'), 'Can you contact Taylor?');
});
