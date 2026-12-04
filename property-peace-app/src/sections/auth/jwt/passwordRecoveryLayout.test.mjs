import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import test from 'node:test';

for (const page of ['forgot-password', 'check-mail', 'reset-password']) {
  test(`${page} uses the shared password recovery layout`, () => {
    const source = readFileSync(new URL(`../../../pages/auth/jwt/${page}.jsx`, import.meta.url), 'utf8');

    assert.match(source, /<PasswordRecoveryLayout\b/);
  });
}

test('the recovery layout uses the focused header and centered house icon', () => {
  const source = readFileSync(new URL('./PasswordRecoveryLayout.jsx', import.meta.url), 'utf8');

  assert.match(source, /<AuthWrapper focused>/);
  assert.match(source, /width: 56,\s*height: 56,\s*mx: 'auto'/);
});
