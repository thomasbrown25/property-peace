import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import test from 'node:test';
import React from 'react';
import { renderToStaticMarkup } from 'react-dom/server';
import { transformSync } from 'esbuild';
import { getLeaseHeaderBalance } from '../../utils/leaseHeaderSummary.js';
import { getOldestUnpaidRentDueDate } from '../../utils/rentBalance.js';

const source = readFileSync(new URL('./leases.jsx', import.meta.url), 'utf8');
const formatCurrency = new Intl.NumberFormat('en-US', { style: 'currency', currency: 'USD' }).format;

function renderBalance(rentRecord, compact) {
  const rowBalance = source.match(/^function LeaseListRentBalance\([\s\S]*?^}/m)?.[0];
  assert.ok(rowBalance, 'The desktop and mobile lease rows need a shared balance display');
  const { code } = transformSync(rowBalance, { loader: 'jsx' });
  const typography = ({ children }) => React.createElement('span', null, children);
  const Balance = new Function(
    'React', 'Typography', 'getLeaseHeaderBalance', 'getOldestUnpaidRentDueDate', 'formatCurrency', 'formatDate',
    `${code}\nreturn LeaseListRentBalance;`
  )(React, typography, getLeaseHeaderBalance, getOldestUnpaidRentDueDate, formatCurrency, () => 'Nov 1, 2026');
  return renderToStaticMarkup(React.createElement(Balance, { rentRecord, compact }));
}

test('the two overdue rows show the $5,700 overdue total and explain the $1,200 still in grace', () => {
  const firstLease = { rentDue: 4500, overdueAmount: 3300, oldestOverdueRentDueDate: '2026-11-01' };
  const secondLease = { rentDue: 2400, overdueAmount: 2400 };

  for (const compact of [false, true]) {
    const firstRow = renderBalance(firstLease, compact);
    const secondRow = renderBalance(secondLease, compact);
    assert.match(firstRow, /\$3,300\.00 overdue/);
    assert.match(firstRow, /\$1,200\.00 in grace period/);
    assert.match(firstRow, /Oldest unpaid due date Nov 1, 2026/);
    assert.doesNotMatch(firstRow, /\$4,500\.00/);
    assert.match(secondRow, /\$2,400\.00 overdue/);
    assert.doesNotMatch(secondRow, /in grace period/);
  }
});

test('current and settled rent keep their due and no-balance labels', () => {
  assert.match(renderBalance({ rentDue: 1200, overdueAmount: 0 }, false), /\$1,200\.00 due/);
  assert.match(renderBalance({ rentDue: 0, overdueAmount: 0 }, true), /No balance due/);
  assert.equal((source.match(/<LeaseListRentBalance\s+rentRecord=\{rentRecord\}/g) ?? []).length, 2);
});

test('the first overdue total uses the portfolio scope unless the lease URL selects a property', () => {
  const selectedProperty = source.match(/^  const selectedProperty = .+;$/m)?.[0];
  const rentPropertyId = source.match(/^  const rentPropertyId = .+;$/m)?.[0];
  const getScope = new Function(
    'requestedPropertyId', 'workspaceProperties', 'storedProperty', 'propertyFilterInitialized',
    `${selectedProperty}\n${rentPropertyId}\nreturn rentPropertyId;`
  );

  assert.equal(getScope(null, [], { id: 42 }, false), null);
  assert.equal(getScope('7', [], { id: 42 }, false), '7');
  assert.equal(getScope(null, [], { id: 42 }, true), 42);
});
