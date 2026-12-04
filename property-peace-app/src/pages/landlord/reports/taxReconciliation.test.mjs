import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import test from 'node:test';
import React from 'react';
import { renderToStaticMarkup } from 'react-dom/server';
import { transformSync } from 'esbuild';
import { formatMoneyCenterDate } from '../../../utils/moneyCenter.js';

const source = readFileSync(new URL('./tax.jsx', import.meta.url), 'utf8');
const surface = ({ children, title }) => React.createElement('div', null, title, children);
const currency = new Intl.NumberFormat('en-US', { style: 'currency', currency: 'USD' }).format;
const button = ({ children, to }) => React.createElement('a', { href: to }, children);

function renderTable(name, props) {
  const component = source.match(new RegExp(`^function ${name}\\([\\s\\S]*?^}`, 'm'))?.[0];
  assert.ok(component);
  const { code } = transformSync(component, { loader: 'jsx' });
  const dependencies = {
    React, currency, formatMoneyCenterDate, Button: button, RouterLink: 'a', MainCard: surface,
    TableContainer: surface, Table: surface, TableHead: surface, TableBody: surface,
    TableRow: surface, TableCell: surface, Typography: surface
  };
  const Table = new Function(...Object.keys(dependencies), `${code}\nreturn ${name};`)(...Object.values(dependencies));
  return renderToStaticMarkup(React.createElement(Table, props));
}

test('Tax Center shows the paid comparison and identifies a $40 expense excluded from deductions', () => {
  const html = renderTable('TaxExpenseAdjustments', { adjustments: [
    { expenseId: 1, description: 'Sample expense', propertyName: 'Oak', paidAmount: 40,
      deductibleAmount: 0, reason: 'Marked non-deductible' }
  ] });

  assert.match(source, /Paid expenses \$\{currency\(taxYearReport\.paidExpenseTotal\)\}/);
  assert.match(html, /Sample expense/);
  assert.match(html, /Marked non-deductible/);
  assert.match(html, /\$40\.00/);
  assert.match(html, /\$0\.00/);
  assert.equal(renderTable('TaxExpenseAdjustments', { adjustments: [] }), '');
});

test('recorded deposits are visible and link to the associated lease payments', () => {
  const html = renderTable('TaxDepositActivity', { payments: [
    { paymentId: 1, leaseId: 20, tenantName: 'Test tenant', propertyName: 'Oak', amount: 400, paymentDate: '2026-12-01', status: 'Held in escrow' },
    { paymentId: 2, leaseId: 23, propertyName: 'Pine', amount: 500, paymentDate: '2026-12-02', status: 'Disposition not recorded', needsReview: true }
  ] });

  assert.match(html, /\$400\.00/);
  assert.match(html, /\$500\.00/);
  assert.match(html, /Held in escrow/);
  assert.match(html, /Disposition not recorded/);
  assert.match(html, /href="\/landlord\/leases\/20\/payment-history"/);
  assert.match(html, /Dec 2, 2026/);
  assert.match(source, /<TaxDepositActivity payments=\{taxReadiness\?\.depositActivity \?\? \[\]\}/);
});

test('ready counts do not contribute to review badges', () => {
  const predicate = source.match(/^const needsTaxReview = .+;$/m)?.[0];
  const count = source.match(/^  const readinessReviewCount = .+;$/m)?.[0];
  const status = source.match(/^  const readinessStatus = .+;$/m)?.[0];
  const getSummary = new Function('readinessItems', `${predicate}\n${count}\n${status}\nreturn { readinessReviewCount, readinessStatus };`);
  const readyItems = [{ status: 'ready', count: 0 }, { status: 'ready', count: 1 }];

  assert.deepEqual(getSummary(readyItems), { readinessReviewCount: 0, readinessStatus: 'Ready' });
  assert.deepEqual(getSummary([...readyItems, { status: 'warning', count: 1 }]), {
    readinessReviewCount: 1, readinessStatus: 'Review needed'
  });
});
