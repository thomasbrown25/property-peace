import assert from 'node:assert/strict';
import test from 'node:test';
import { getWrenScopeSwitch, isWrenScopeSwitchCommand } from './wrenScopeSwitch.js';

test('keeps an existing conversation in place when selecting a different property scope', () => {
  assert.deepEqual(getWrenScopeSwitch({ conversationId: 42, currentPropertyId: null, propertyId: 155 }), {
    kind: 'message',
    prompt: 'Switch my scope to property #155.'
  });
  assert.deepEqual(getWrenScopeSwitch({ conversationId: 42, currentPropertyId: 155, propertyId: null }), {
    kind: 'message',
    prompt: 'Switch my scope to all properties.'
  });
});

test('changes a draft scope locally without creating a chat or sending a command', () => {
  assert.deepEqual(getWrenScopeSwitch({ conversationId: null, currentPropertyId: null, propertyId: 155 }), {
    kind: 'local',
    propertyId: '155'
  });
  assert.deepEqual(getWrenScopeSwitch({ conversationId: null, currentPropertyId: 155, propertyId: null }), {
    kind: 'local',
    propertyId: null
  });
});

test('does nothing when the requested scope is already selected', () => {
  assert.deepEqual(getWrenScopeSwitch({ conversationId: 42, currentPropertyId: 155, propertyId: '155' }), { kind: 'none' });
  assert.deepEqual(getWrenScopeSwitch({ conversationId: null, currentPropertyId: null, propertyId: null }), { kind: 'none' });
});

test('does not turn an invalid property selection into an all-properties scope', () => {
  assert.deepEqual(getWrenScopeSwitch({ conversationId: 42, currentPropertyId: 155, propertyId: 'not-a-record' }), { kind: 'none' });
});

test('recognizes typed scope commands before stale property choices can consume them', () => {
  assert.equal(isWrenScopeSwitchCommand('Switch my scope to Shannon House Property only.'), true);
  assert.equal(isWrenScopeSwitchCommand('Change the chat scope to all properties.'), true);
  assert.equal(isWrenScopeSwitchCommand('Switch back to all properties.'), true);
  assert.equal(isWrenScopeSwitchCommand('Please switch my scope back to my whole portfolio.'), true);
  assert.equal(isWrenScopeSwitchCommand("Reset this chat's scope."), true);
  assert.equal(isWrenScopeSwitchCommand('Tell me about Shannon House Property.'), false);
});
