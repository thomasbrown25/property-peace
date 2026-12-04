import test from 'node:test';
import assert from 'node:assert/strict';

import { createPasswordResetApi, isInvalidPasswordResetLink } from './passwordReset.js';

test('requestReset posts the email to the shared forgot-password endpoint', async () => {
  const calls = [];
  const api = createPasswordResetApi({
    post: async (url, body) => {
      calls.push({ url, body });
      return { data: { success: true } };
    }
  });

  const result = await api.requestReset('person@example.com');

  assert.deepEqual(calls, [{
    url: '/api/user/forgot-password',
    body: { email: 'person@example.com' }
  }]);
  assert.deepEqual(result, { success: true });
});

test('completeReset posts the token and new password to the reset endpoint', async () => {
  const calls = [];
  const api = createPasswordResetApi({
    post: async (url, body) => {
      calls.push({ url, body });
      return { data: { success: true, message: 'Your password has been reset.' } };
    }
  });

  await api.completeReset('opaque-token', 'NewPassword1!');

  assert.deepEqual(calls, [{
    url: '/api/user/reset-password',
    body: { token: 'opaque-token', newPassword: 'NewPassword1!' }
  }]);
});

test('only the API response for an expired or invalid link requires a new link', () => {
  const invalid = { status: 400, message: 'This password reset link is invalid or has expired.' };

  assert.equal(isInvalidPasswordResetLink(invalid), true);
  assert.equal(isInvalidPasswordResetLink({ status: 400, message: 'Password is too common' }), false);
  assert.equal(isInvalidPasswordResetLink({ ...invalid, status: 500 }), false);
  assert.equal(isInvalidPasswordResetLink({ message: 'Network Error' }), false);
});
