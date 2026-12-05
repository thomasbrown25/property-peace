import assert from 'node:assert/strict';
import test from 'node:test';

import { presentPersistedWrenAssistantMessage, presentPersistedWrenUserMessage } from './wrenHistoryPresentation.js';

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

test('replaces known stale legacy assistant replies without changing ordinary history', () => {
  const warning = 'This older Wren answer may be incomplete or out of date. Ask the question again for a current answer.';
  assert.equal(presentPersistedWrenAssistantMessage('assistant', "I'm Percy, your property assistant."), warning);
  assert.equal(presentPersistedWrenAssistantMessage('assistant', "I can't access tenant details in Percy right now."), warning);
  assert.equal(presentPersistedWrenAssistantMessage('assistant', 'Rent collection is unavailable.'), warning);
  assert.equal(presentPersistedWrenAssistantMessage('assistant', 'Wren found two overdue leases.'), 'Wren found two overdue leases.');
  assert.equal(presentPersistedWrenAssistantMessage('assistant', 'Percy is the tenant on the overdue lease.'), 'Percy is the tenant on the overdue lease.');
  assert.equal(presentPersistedWrenAssistantMessage('user', 'Was Percy mentioned?'), 'Was Percy mentioned?');
});
