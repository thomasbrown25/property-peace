import assert from 'node:assert/strict';
import test from 'node:test';
import { readFileSync } from 'node:fs';

const source = (name) => readFileSync(new URL(`./${name}`, import.meta.url), 'utf8');

test('legacy lease creation paths share the inclusive calendar month calculation', () => {
  const builder = source('LeaseBuilderWizard.jsx');
  const bulkReview = source('BulkLeaseReviewStep.jsx');

  assert.match(builder, /import \{ calendarLeaseMonths \} from 'utils\/leaseTermProgress'/);
  assert.match(builder, /calendarLeaseMonths\(leaseTerms\.startDate, leaseTerms\.endDate\) \|\| 12/);
  assert.match(bulkReview, /import \{ calendarLeaseMonths \} from 'utils\/leaseTermProgress'/);
  assert.match(bulkReview, /return calendarLeaseMonths\(startDate, endDate\) \|\| 12/);
});
