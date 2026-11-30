import test from 'node:test';
import assert from 'node:assert/strict';
import { buildChecklistPortfolioRows, buildReportComparisonPath, buildReportPath, formatHandoffProgress, getChecklistIntent, getConditionReportPercent, getHandoffItems, getLegacyReportPhase } from './leaseTransitionChecklists.mjs';
import { buildLeaseMoveInReadiness } from './leaseMoveIn.js';

test('returns to the originating checklist from its scoped report', () => {
  assert.equal(buildReportPath({ id: 12, propertyId: 3, unitId: 5 }, 9), '/landlord/checklists/property/3/unit/5/checklist/12?handoff=9');
  assert.equal(buildReportPath({ id: 12, propertyId: 3 }), '/landlord/checklists/property/3/checklist/12');
});

test('counts applicable tasks and only saved completion', () => {
  assert.deepEqual(formatHandoffProgress([{ status: 'done' }, { status: 'notApplicable' }, { status: 'pending' }]), { done: 1, total: 2, percent: 50 });
});

test('condition report percentage counts saved item progress and completed reports', () => {
  assert.equal(getConditionReportPercent(null), 0);
  assert.equal(getConditionReportPercent({ items: [] }), 0);
  assert.equal(getConditionReportPercent({ items: [{ condition: 'GOOD' }, { isChecked: true }, {}] }), 67);
  assert.equal(getConditionReportPercent({ isCompleted: true, items: [] }), 100);
});

test('move-in progress uses the five visible tasks and keeps their persisted statuses', () => {
  const items = [
    { key: 'lease-records', status: 'done' }, { key: 'share-records', status: 'pending' },
    { key: 'access-devices', status: 'done' }, { key: 'condition-report', status: 'pending' },
    { key: 'unit-ready', status: 'pending' }, { key: 'confirm-handoff', status: 'done' }, { key: 'utilities', status: 'done' }
  ];
  const moveIn = getHandoffItems({ phase: 'moveIn', items });

  assert.deepEqual(moveIn.map(({ key }) => key), ['confirm-handoff', 'unit-ready', 'condition-report', 'access-devices', 'share-records']);
  assert.deepEqual(formatHandoffProgress(moveIn), { done: 2, total: 5, percent: 40 });
  assert.equal(getHandoffItems({ phase: 'moveOut', items }), items);
});

test('compares reports for the same rental and preserves legacy enum recognition', () => {
  const baseline = { id: 9, propertyId: 3, unitId: 5 };
  assert.equal(buildReportComparisonPath(baseline, { ...baseline, id: 12 }), '/landlord/checklists/property/3/unit/5/compare/9/12');
  assert.equal(buildReportComparisonPath(baseline, { ...baseline, id: 12, unitId: 8 }), null);
  assert.equal(getLegacyReportPhase('moveInChecklist'), 'moveIn');
  assert.equal(getLegacyReportPhase(41), 'moveOut');
  assert.equal(getLegacyReportPhase('conditionReport'), null);
});

test('only the allowlisted campaign intent can continue through registration', () => {
  assert.equal(getChecklistIntent('?intent=move-in-checklist'), 'move-in-checklist');
  assert.equal(getChecklistIntent('?intent=https://example.com'), null);
});

test('a historical inspection cannot mark a live handoff complete', () => {
  const evidence = { lease: { id: 7 }, checklists: [{ id: 2, leaseId: 7, checklistType: 40, isCompleted: true }] };
  const status = (transitionChecklists) => buildLeaseMoveInReadiness({ ...evidence, transitionChecklists }).steps.find((step) => step.key === 'checklist').status;
  assert.equal(status([]), 'pending');
  assert.equal(status(null), 'unavailable');
  assert.equal(status([{ leaseId: 7, phase: 'moveIn', items: [{ key: 'condition-report', status: 'done' }] }]), 'complete');
});

test('portfolio reserves checklist rows for handoffs and lists standalone inspections as reports', () => {
  const rows = buildChecklistPortfolioRows(
    [{ id: 10, propertyId: 2, phase: 'moveIn', items: [{ key: 'confirm-handoff', status: 'done' }], updatedAt: '2026-11-20T12:00:00Z' }],
    [
      { id: 11, propertyId: 2, checklistType: 41, title: 'Maple House — Move-Out Checklist', isCompleted: false, createdAt: '2026-11-10T12:00:00Z' },
      { id: 10, propertyId: 3, unitId: 5, checklistType: 44, title: 'Annual inspection', isCompleted: true, createdAt: '2026-11-25T12:00:00Z' }
    ]
  );

  assert.deepEqual(rows.map(({ kind, path, title, complete }) => [kind, path, title, complete]), [
    ['report', '/landlord/checklists/property/3/unit/5/checklist/10', 'Annual inspection', true],
    ['moveIn', '/landlord/checklists/handoff/10', 'Move-in checklist', true],
    ['report', '/landlord/checklists/property/2/checklist/11', 'Move-out condition report', false]
  ]);
});

test('portfolio opens linked inspections through their checklist and keeps comparison links', () => {
  const rental = { propertyId: 3, unitId: 5, leaseId: 7 };
  const moveInReport = { ...rental, id: 12, checklistType: 40, counterpartChecklistId: 13 };
  const moveOutReport = { ...rental, id: 13, checklistType: 41 };
  const moveIn = { ...rental, id: 1, phase: 'moveIn', items: [], conditionReportId: 12, conditionReport: moveInReport };
  const moveOut = { ...rental, id: 2, phase: 'moveOut', items: [], conditionReport: moveOutReport };
  const rows = buildChecklistPortfolioRows([moveIn, moveOut], [moveInReport, moveOutReport]);

  assert.deepEqual(rows.map((row) => row.path), ['/landlord/checklists/handoff/1', '/landlord/checklists/handoff/2']);
  assert.equal(rows[0].comparePath, '/landlord/checklists/property/3/unit/5/compare/12/13');
  const mixed = buildChecklistPortfolioRows([moveIn], [moveInReport, moveOutReport]);
  assert.equal(mixed[0].comparePath, rows[0].comparePath);
  assert.equal(mixed[1].kind, 'report');
  assert.equal(buildChecklistPortfolioRows([moveIn, { ...moveOut, leaseId: 8 }], [])[0].comparePath, undefined);
});
