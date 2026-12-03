import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import test from 'node:test';

for (const page of ['forgot-password', 'check-mail']) {
  test(`${page} uses the current branding without the legacy navigation header`, () => {
    const source = readFileSync(new URL(`../../../pages/auth/jwt/${page}.jsx`, import.meta.url), 'utf8');

    assert.match(source, /<AuthWrapper focused>/);
  });
}
