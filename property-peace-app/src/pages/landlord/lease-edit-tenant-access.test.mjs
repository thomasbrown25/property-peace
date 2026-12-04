import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import test from 'node:test';

const source = readFileSync(new URL('./lease-edit.jsx', import.meta.url), 'utf8');

test('lease editing saves tenant records without creating tenant accounts', () => {
  assert.doesNotMatch(source, /\/api\/user\/register/);
  assert.doesNotMatch(source, /createAccount|accountCreationMethod/);
  assert.doesNotMatch(source, /password:/);
  assert.match(source, /PhoneNumber: tenant\.phoneNumber \|\| null/);
  assert.doesNotMatch(source, /tenantPayload\.UserId/);
});

test('lease editing permits either contact method for a new tenant', () => {
  assert.match(source, /At least an email address or phone number is required/);
  assert.match(source, /email: Yup\.string\(\)\.email\('Invalid email'\)\.nullable\(\)/);
});
