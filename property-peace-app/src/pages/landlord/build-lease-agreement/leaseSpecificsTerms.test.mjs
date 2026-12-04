import assert from 'node:assert/strict';
import test from 'node:test';
import { readFileSync } from 'node:fs';

const source = readFileSync(new URL('./lease-specifics.jsx', import.meta.url), 'utf8');

test('agreement saves use the shared inclusive calendar lease length', () => {
  assert.match(source, /import \{ calendarLeaseMonths \} from 'utils\/leaseTermProgress'/);
  assert.equal((source.match(/calculatedLeaseLength = calendarLeaseMonths\(startDate, endDate\);/g) || []).length, 2);
});
