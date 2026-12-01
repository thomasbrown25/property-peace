import assert from 'node:assert/strict';
import test from 'node:test';
import { chooseWrenPropertyContext, readWrenPropertyContextChoice } from './wrenPropertyContext.js';

const choice = readWrenPropertyContextChoice({
  ChatPropertyId: 99, ChatPropertyName: 'Shannon House Property', PagePropertyId: 101, PagePropertyName: 'Victoria Avenue'
});

test('requires an unambiguous named or relative property choice', () => {
  assert.equal(chooseWrenPropertyContext('I mean Shannon House, please.', choice), '99');
  assert.equal(chooseWrenPropertyContext('This property.', choice), '101');
  assert.equal(chooseWrenPropertyContext('yes', choice), null);
  assert.equal(chooseWrenPropertyContext('Shannon House and Victoria Avenue', choice), null);
  assert.equal(readWrenPropertyContextChoice({ ...choice, pagePropertyId: '99' }), null);
});
