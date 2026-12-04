import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import test from 'node:test';

const read = (name) => readFileSync(new URL(`./${name}`, import.meta.url), 'utf8');
const readPage = (name) => readFileSync(new URL(`../../../pages/tenant/${name}`, import.meta.url), 'utf8');

test('tenant invite email delivery uses a fresh Turnstile token for the initial code', () => {
  const source = read('TenantInviteAcceptForm.jsx');
  assert.match(source, /VITE_TURNSTILE_SITE_KEY/);
  assert.match(source, /<TurnstileCheckbox/);
  assert.match(source, /botChallengeToken/);
  assert.match(source, /botChallengeToken: turnstileRequired \? botChallengeToken : null/);
  assert.match(source, /setBotChallengeResetKey\(\(current\) => current \+ 1\)/);
});

test('tenant invite verification requests a fresh challenge before each resend', () => {
  const source = read('TenantInviteVerifyForm.jsx');
  assert.match(source, /VITE_TURNSTILE_SITE_KEY/);
  assert.match(source, /<TurnstileCheckbox/);
  assert.match(source, /botChallengeToken: resendToken/);
  assert.match(source, /tenantInviteResendChallenge/);
  assert.match(source, /setResendToken\(null\)/);
});

test('invite routing distinguishes an existing account from an unlinked tenant record', () => {
  const acceptPage = readPage('invite-accept.jsx');
  const personalInfoPage = readPage('invite-personal-info.jsx');
  assert.match(acceptPage, /inviteData\?\.hasExistingAccount === true/);
  assert.doesNotMatch(acceptPage, /tenant\?\.userId === null/);
  assert.match(personalInfoPage, /TenantInviteAcceptForm/);
  assert.doesNotMatch(personalInfoPage, /TenantInvitePersonalInfoForm/);
});

test('new tenant signup clears stale existing-user state and legacy links use the OTP invite route', () => {
  const acceptForm = read('TenantInviteAcceptForm.jsx');
  const legacyPage = readPage('register.jsx');
  assert.match(acceptForm, /sessionStorage\.removeItem\('isExistingUserInvite'\)/);
  assert.match(legacyPage, /Navigate/);
  assert.match(legacyPage, /\/tenant\/invite\/\$\{token\}/);
  assert.match(legacyPage, /replace/);
});
