import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import test from 'node:test';

const read = relative => readFileSync(new URL(`../${relative}`, import.meta.url), 'utf8');

test('tenant maintenance starts with assistant and uses form only on assistant failure', () => {
  const maintenance = read('pages/tenant/maintenance.jsx');
  assert.match(maintenance, /agentFailed \? <TenantMaintenanceFormDrawer/);
  assert.match(maintenance, /onUnavailable=\{\(\) => setAgentFailed\(true\)\}/);
  assert.match(maintenance, /setAgentFailed\(false\); setAgentDrawerOpen\(true\)/);
});

test('landlord opens the themed manual form and uses the canonical create command', () => {
  const landlord = read('components/drawers/LandlordMaintenanceDrawer.jsx');
  const form = read('components/drawers/MaintenanceAddDrawer.jsx');
  assert.match(landlord, /<MaintenanceAddDrawer\s+initialValues=\{drawer\.maintenanceAddInitialValues\}/);
  assert.doesNotMatch(landlord, /MaintenanceAgentDrawer/);
  assert.match(form, /<ThemeAdaptiveDrawer/);
  assert.match(form, /maintenanceWorkflowAPI\.create\(/);
  assert.doesNotMatch(form, /analyzeMaintenanceRequest/);
  for (const field of ['property', 'unit', 'priority']) {
    assert.match(form, new RegExp(`<FormLabel id="maintenance-${field}-label"[\\s\\S]*?<TextField\\s+id="maintenance-${field}"[\\s\\S]*?selectProps\\('maintenance-${field}-label'\\)`));
  }
});

test('ambiguous web chat failures do not blindly retry the submit', () => {
  const agent = read('pages/tenant/MaintenanceAgentDrawer.jsx');
  assert.match(agent, /onUnavailable && msgHistory\.length === 0/);
  assert.match(agent, /setUncertainSubmission\(true\)/);
  assert.match(agent, /Check your maintenance requests before trying again/);
  assert.match(agent, /if \(!text \|\| loading \|\| uncertainSubmission\) return/);
});
