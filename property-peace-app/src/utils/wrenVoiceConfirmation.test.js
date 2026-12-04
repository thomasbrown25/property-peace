import assert from 'node:assert/strict';
import test from 'node:test';
import { latestWrenConfirmation, parseWrenVoiceConfirmation } from './wrenVoiceConfirmation.js';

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

test('a tenant message requires an unambiguous approval of the pending send', () => {
  assert.equal(parseWrenVoiceConfirmation('Yes, send it.', 'Send tenant message'), true);
  assert.equal(parseWrenVoiceConfirmation('No, don’t send it.', 'Send tenant message'), false);
  assert.equal(parseWrenVoiceConfirmation('Send the message.', 'Send tenant message'), true);
  assert.equal(parseWrenVoiceConfirmation('Send it to Jordan.', 'Send tenant message'), null);
  assert.equal(parseWrenVoiceConfirmation('Yes, send it after editing the wording.', 'Send tenant message'), null);
  assert.equal(parseWrenVoiceConfirmation('Send it.', 'Record rent payment'), null);
});

test('a confirmation must be the only live preview and the latest chat message', () => {
  const now = Date.parse('2026-12-03T15:00:00Z');
  const preview = (id, expiresAt = '2026-12-03T15:05:00Z') => ({
    id, role: 'assistant', pendingConfirmation: { id, status: 'Pending', expiresAt }
  });
  const expired = preview(1, '2026-12-03T14:59:00Z');
  const latest = preview(2);
  assert.equal(latestWrenConfirmation([expired, latest], now), latest);
  assert.equal(latestWrenConfirmation([preview(1), latest], now), null);
  assert.equal(latestWrenConfirmation([latest, { id: 3, role: 'user' }], now), null);
  assert.equal(latestWrenConfirmation([expired], now), null);
});

test('an older message preview cannot block or replace the latest tenant send approval', () => {
  const sendPreview = (id) => ({ id, role: 'assistant', pendingConfirmation: {
    id, status: 'Pending', actionLabel: 'Send tenant message'
  } });
  const recent = sendPreview(3);
  assert.equal(latestWrenConfirmation([sendPreview(1), { id: 2, role: 'user' }, recent]), recent);
});
