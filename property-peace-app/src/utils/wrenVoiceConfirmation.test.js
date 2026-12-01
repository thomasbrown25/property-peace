import assert from 'node:assert/strict';
import test from 'node:test';
import { parseWrenVoiceConfirmation } from './wrenVoiceConfirmation.js';

test('voice confirmation accepts unequivocal natural confirmations and cancellations', () => {
  assert.equal(parseWrenVoiceConfirmation('confirm the change'), true);
  assert.equal(parseWrenVoiceConfirmation('Yes, confirm.'), true);
  assert.equal(parseWrenVoiceConfirmation('cancel the change'), false);
  assert.equal(parseWrenVoiceConfirmation('Do not make that change'), false);
  assert.equal(parseWrenVoiceConfirmation('Yes please'), true);
  assert.equal(parseWrenVoiceConfirmation('Go ahead and do it'), true);
  assert.equal(parseWrenVoiceConfirmation('No thanks'), false);
  assert.equal(parseWrenVoiceConfirmation('Never mind'), false);
  assert.equal(parseWrenVoiceConfirmation('confirm the change and email the tenant'), null);
});

test('spoken approval of a named operation must match the pending action', () => {
  assert.equal(parseWrenVoiceConfirmation('Yes, record that payment.', 'Record rent payment'), true);
  assert.equal(parseWrenVoiceConfirmation('Go ahead and publish it.', 'Publish listing'), true);
  assert.equal(parseWrenVoiceConfirmation('Yes, record that payment.', 'Record expense'), null);
  assert.equal(parseWrenVoiceConfirmation('Publish it and email the tenant.', 'Publish listing'), null);
  assert.equal(parseWrenVoiceConfirmation('No, don’t publish it.', 'Publish listing'), false);
});
