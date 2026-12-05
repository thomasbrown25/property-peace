import assert from 'node:assert/strict';
import test from 'node:test';
import { latestWrenResponseScope, readWrenResponseScope } from './wrenResponseScope.js';

test('reads an explicit portfolio response scope separately from the conversation property', () => {
  assert.deepEqual(readWrenResponseScope({ responseScope: { propertyId: null } }), { propertyId: null });
  assert.deepEqual(readWrenResponseScope({ ResponseScope: { PropertyId: 155 } }), { propertyId: '155' });
});

test('does not treat a missing or malformed response scope as a portfolio scope', () => {
  assert.equal(readWrenResponseScope({}), undefined);
  assert.equal(readWrenResponseScope({ responseScope: { propertyId: 'not-a-record' } }), undefined);
});

test('restores the latest explicit response scope from persisted messages', () => {
  assert.deepEqual(latestWrenResponseScope([
    { responseScope: { propertyId: null } },
    { content: 'No response metadata on this user turn.' },
    { ResponseScope: { PropertyId: 155 } }
  ]), { propertyId: '155' });
  assert.equal(latestWrenResponseScope([{ content: 'Legacy message' }]), undefined);
});
