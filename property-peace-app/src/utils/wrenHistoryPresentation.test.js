import assert from 'node:assert/strict';
import test from 'node:test';

import { presentPersistedWrenUserMessage } from './wrenHistoryPresentation.js';

test('marks an unrecoverably redacted user question for a current retry', () => {
  assert.equal(presentPersistedWrenUserMessage('user', '[PERSON]?'), 'This earlier question hid a property or tenant name. Ask it again for a current answer.');
  assert.equal(presentPersistedWrenUserMessage('user', '[ADDRESS]?'), 'This earlier question hid a property or tenant name. Ask it again for a current answer.');
});

test('does not present an embedded redaction marker as a readable question', () => {
  assert.equal(
    presentPersistedWrenUserMessage('user', 'How much rent is overdue for [PERSON]?'),
    'This earlier question hid a property or tenant name. Ask it again for a current answer.'
  );
});

test('does not change assistant messages or ordinary user messages', () => {
  assert.equal(presentPersistedWrenUserMessage('assistant', '[PERSON]?'), '[PERSON]?');
  assert.equal(presentPersistedWrenUserMessage('user', 'Can you contact Taylor?'), 'Can you contact Taylor?');
});
