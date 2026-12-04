import assert from 'node:assert/strict';
import test from 'node:test';
import { readFile } from 'node:fs/promises';

const taxCenter = await readFile(new URL('../pages/landlord/reports/tax.jsx', import.meta.url), 'utf8');

test('Tax Center reloads current-year totals after a successful finance mutation', () => {
  assert.match(taxCenter, /import \{ useDrawer \} from 'contexts\/DrawerContext';/);
  assert.match(taxCenter, /const drawer = useDrawer\(\);/);
  assert.match(taxCenter, /\[landlordId, taxYear, drawer\.financeMutationVersion\]/);
  assert.match(taxCenter, /const requestId = \+\+taxRequestSequence\.current;/);
  assert.match(taxCenter, /if \(requestId !== taxRequestSequence\.current\) return;/);
  assert.match(taxCenter, /if \(requestId === taxRequestSequence\.current\) setTaxLoading\(false\);/);
});
