import test from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { createRequire } from 'node:module';
import { loadDashboardActivity, RECENT_ACTIVITY_LIMIT } from './dashboardActivity.mjs';
const require = createRequire(import.meta.url);
const parser = require('@babel/parser');

test('recent activity requests three records in organization scope and caps oversized responses', async () => {
  const items = Array.from({ length: 9 }, (_, id) => ({ id }));
  const client = { get: async (url, config) => {
    assert.equal(url, '/api/activities');
    assert.deepEqual(config.params, { page: 1, pageSize: 3 });
    assert.equal(config.headers['X-Organization-Id'], '7');
    return { data: { success: true, data: { activities: items } } };
  } };
  assert.equal(RECENT_ACTIVITY_LIMIT, 3);
  assert.deepEqual(await loadDashboardActivity(client, 7), items.slice(0, 3));
});

test('activity failures do not masquerade as no recent activity', async () => {
  await assert.rejects(loadDashboardActivity({ get: async () => ({ data: { success: false } }) }, 1));
});

test('dashboard sidebar shows recent activity without loading or showing Stripe accounts', () => {
  const sidebar = readFileSync(new URL('./OwnerHomeSidebar.jsx', import.meta.url), 'utf8');
  const home = readFileSync(new URL('./OwnerTodayHome.jsx', import.meta.url), 'utf8');
  for (const source of [sidebar, home]) parser.parse(source, { sourceType: 'module', plugins: ['jsx'] });
  assert.match(sidebar, /component="aside" aria-labelledby="owner-recent-activity-heading"/);
  assert.match(sidebar, /id="owner-recent-activity-heading"[^>]*>Recent activity<\/Typography>/);
  assert.match(sidebar, /to="\/landlord\/activity"[^>]*>View all<\/Link>/);
  assert.doesNotMatch(sidebar, /Stripe account|owner-home-accounts|loadDashboardAccounts/);
  assert.match(sidebar, /\['owner-home-activity', organizationId, userId\]/);
  assert.match(home, /gridTemplateAreas: \{ xs: '"setup" "main" "sidebar"', lg: '"main setup" "main sidebar"' \}/);
  assert.match(home, /gridTemplateColumns: \{ xs: 'minmax\(0, 1fr\)', lg: 'minmax\(0, 1fr\) 320px' \}/);
  const propertiesIndex = home.indexOf('aria-labelledby="owner-properties-heading"');
  const sidebarIndex = home.indexOf("gridArea: 'sidebar'");
  const attentionIndex = home.indexOf('<OwnerNeedsAttention');
  const quickActionsIndex = home.indexOf('<OwnerQuickActions');
  const recentActivityIndex = home.indexOf('<OwnerHomeSidebar');
  assert.ok(propertiesIndex >= 0 && sidebarIndex > propertiesIndex);
  assert.ok(attentionIndex > sidebarIndex && quickActionsIndex > attentionIndex && recentActivityIndex > quickActionsIndex);
});

test('the dashboard Needs attention section presents an all-caught-up state', () => {
  const attention = readFileSync(new URL('./OwnerNeedsAttention.jsx', import.meta.url), 'utf8');
  parser.parse(attention, { sourceType: 'module', plugins: ['jsx'] });
  assert.match(attention, />\s*Needs attention\s*<\/Typography>/);
  assert.match(attention, /All caught up/);
});
