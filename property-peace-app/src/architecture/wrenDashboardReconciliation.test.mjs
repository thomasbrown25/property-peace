import assert from 'node:assert/strict';
import test from 'node:test';
import { readFileSync } from 'node:fs';

const context = readFileSync(new URL('../contexts/WrenConversationContext.jsx', import.meta.url), 'utf8');
const center = readFileSync(new URL('../pages/landlord/ai-center.jsx', import.meta.url), 'utf8');

test('Wren maps and renders complete dashboard reconciliation sections separately from generic cards', () => {
  assert.match(context, /mapDashboardReconciliation/);
  assert.match(context, /dashboardReconciliation: mapDashboardReconciliation/);
  assert.match(context, /dashboardReconciliation: readField\(value, 'dashboardReconciliation', 'DashboardReconciliation'\)/);
  assert.match(center, /message\.dashboardReconciliation/);
  assert.match(center, /\['Scheduled rent', message\.dashboardReconciliation\.scheduledRent\]/);
  assert.match(center, /\['Cash receipts', message\.dashboardReconciliation\.cashReceipts\]/);
});
