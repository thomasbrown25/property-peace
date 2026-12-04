import assert from 'node:assert/strict';
import { describe, it } from 'node:test';

import { calendarLeaseMonths, getLeaseTermProgress } from './leaseTermProgress.js';

describe('getLeaseTermProgress', () => {
  it('keeps a stored 12-month term when its dates span eleven calendar months', () => {
    const result = getLeaseTermProgress({
      startDate: '2026-01-01',
      endDate: '2026-12-31',
      leaseLength: 12
    }, new Date(2026, 0, 1));

    assert.deepEqual(result, {
      current: 1,
      total: 12,
      progress: 0,
      daysLeft: 364,
      overDays: null
    });
  });

  it('corrects older stored eleven-month values when inclusive dates span twelve months', () => {
    const result = getLeaseTermProgress({
      startDate: '2026-01-01',
      endDate: '2026-12-31',
      leaseLength: 11
    }, new Date(2026, 0, 1));

    assert.equal(result.total, 12);
  });

  it('uses calendar months with an inclusive month-end when no stored length is available', () => {
    const result = getLeaseTermProgress({
      startDate: '2026-01-01',
      endDate: '2026-12-31'
    }, new Date(2026, 0, 1));

    assert.equal(result.total, 12);
    assert.equal(result.current, 1);
  });

  it('does not advance a term before its next monthly anniversary', () => {
    const result = getLeaseTermProgress({
      startDate: '2026-01-31',
      endDate: '2027-01-30',
      leaseLength: 12
    }, new Date(2026, 1, 1));

    assert.equal(result.current, 1);
  });

  it('counts a January 31 through February month-end term as one month', () => {
    assert.equal(calendarLeaseMonths('2026-01-31', '2026-02-28'), 1);
    assert.equal(calendarLeaseMonths('2028-01-31', '2028-02-29'), 1);
  });

  it('uses the same calendar calculation for month-to-month leases', () => {
    const result = getLeaseTermProgress({
      startDate: '2026-01-31',
      endDate: '2026-02-28',
      leaseLength: -1
    }, new Date(2026, 1, 1));

    assert.equal(result.total, 1);
    assert.equal(result.current, 1);
  });
});
