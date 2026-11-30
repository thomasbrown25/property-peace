import { getRoomProgress } from './checklistRoomProgress.mjs';

export const MOVE_IN_INTENT = 'move-in-checklist';
const INTENT_STORAGE_KEY = 'property-peace:registration-intent';
const moveInTaskKeys = ['confirm-handoff', 'unit-ready', 'condition-report', 'access-devices', 'share-records'];

export function getChecklistIntent(search) {
  return new URLSearchParams(search).get('intent') === MOVE_IN_INTENT ? MOVE_IN_INTENT : null;
}

export function rememberChecklistIntent(search) {
  if (typeof window !== 'undefined' && getChecklistIntent(search)) window.sessionStorage.setItem(INTENT_STORAGE_KEY, MOVE_IN_INTENT);
}

export function readChecklistIntent() {
  return typeof window !== 'undefined' && window.sessionStorage.getItem(INTENT_STORAGE_KEY) === MOVE_IN_INTENT;
}

export function clearChecklistIntent() {
  if (typeof window !== 'undefined') window.sessionStorage.removeItem(INTENT_STORAGE_KEY);
}

export function getSignupDestination() {
  return readChecklistIntent() ? `/landlord/checklists?intent=${MOVE_IN_INTENT}` : '/landlord/dashboard?welcome=signup';
}

export function buildReportPath(report, handoffId) {
  const property = `/landlord/checklists/property/${report.propertyId}`;
  const home = report.unitId ? `${property}/unit/${report.unitId}` : property;
  return `${home}/checklist/${report.id}${handoffId ? `?handoff=${handoffId}` : ''}`;
}

export function buildReportComparisonPath(moveIn, moveOut, unitId = moveIn?.unitId) {
  if (!moveIn?.id || !moveOut?.id || moveIn.id === moveOut.id || Number(moveIn.propertyId) !== Number(moveOut.propertyId)) return null;
  if (moveIn.unitId && moveOut.unitId && Number(moveIn.unitId) !== Number(moveOut.unitId)) return null;
  const property = `/landlord/checklists/property/${moveIn.propertyId}`;
  return `${unitId ? `${property}/unit/${unitId}` : property}/compare/${moveIn.id}/${moveOut.id}`;
}

export function getLegacyReportPhase(type) {
  const key = String(type).toLowerCase().replace(/[^a-z0-9]/g, '');
  if (key === '40' || key === 'moveinchecklist') return 'moveIn';
  if (key === '41' || key === 'moveoutchecklist') return 'moveOut';
  return null;
}

export function formatHandoffProgress(items) {
  const total = items.filter((item) => item.status !== 'notApplicable').length;
  const done = items.filter((item) => item.status === 'done').length;
  return { done, total, percent: total ? Math.round(100 * done / total) : 0 };
}

export function getConditionReportPercent(report) {
  return report?.isCompleted ? 100 : getRoomProgress(report?.items ?? []).pct;
}

export function getHandoffItems(record) {
  const items = record.items ?? [];
  if (record.phase !== 'moveIn') return items;

  const tasksByKey = new Map(items.map((item) => [item.key, item]));
  return moveInTaskKeys.map((key) => tasksByKey.get(key)).filter(Boolean);
}

export function handoffTitle(phase) {
  return phase === 'moveOut' ? 'Move-out checklist' : 'Move-in checklist';
}

export function buildChecklistComparisonPaths(records, section, unitId) {
  const paths = new Map();
  if (section === 'handoff') {
    const rentalKey = (record) => `${record.propertyId}/${record.unitId}/${record.leaseId}`;
    const moveOuts = new Map(records.filter((record) => record.phase === 'moveOut' && record.leaseId).map((record) => [rentalKey(record), record]));
    for (const record of records) {
      if (record.phase !== 'moveIn' || !record.leaseId) continue;
      const path = buildReportComparisonPath(record.conditionReport, moveOuts.get(rentalKey(record))?.conditionReport, record.unitId);
      if (path) paths.set(record.id, path);
    }
  } else {
    const reportsById = new Map(records.map((record) => [record.id, record]));
    for (const record of records) {
      if (getLegacyReportPhase(record.checklistType) !== 'moveIn') continue;
      const moveOut = reportsById.get(record.counterpartChecklistId);
      if (getLegacyReportPhase(moveOut?.checklistType) !== 'moveOut') continue;
      const path = buildReportComparisonPath(record, moveOut, unitId || record.unitId);
      if (path) paths.set(record.id, path);
    }
  }
  return paths;
}

export function buildChecklistPortfolioRows(handoffs, reports) {
  const updatedAt = ({ record }) => Date.parse(record.updatedAt || record.createdAt || record.inspectionDate) || 0;
  const reportIdFor = (handoff) => handoff.conditionReportId ?? handoff.conditionReport?.id;
  const linkedReportIds = new Set(handoffs.map(reportIdFor).filter((id) => id != null).map(String));
  const handoffComparisons = buildChecklistComparisonPaths(handoffs, 'handoff');
  const reportComparisons = buildChecklistComparisonPaths(reports, 'reports');
  const rows = [
    ...handoffs.map((record) => {
      const progress = formatHandoffProgress(getHandoffItems(record));
      return {
        record,
        kind: record.phase,
        path: `/landlord/checklists/handoff/${record.id}`,
        comparePath: handoffComparisons.get(record.id) ?? reportComparisons.get(reportIdFor(record)),
        title: handoffTitle(record.phase),
        complete: progress.total > 0 && progress.done === progress.total,
        progress: `${progress.done} of ${progress.total} complete`
      };
    }),
    ...reports.filter((record) => !linkedReportIds.has(String(record.id))).map((record) => {
      const phase = getLegacyReportPhase(record.checklistType);
      return {
        record,
        kind: 'report',
        path: buildReportPath(record),
        comparePath: reportComparisons.get(record.id),
        title: phase ? `${phase === 'moveIn' ? 'Move-in' : 'Move-out'} condition report` : record.title || 'Condition report',
        complete: record.isCompleted
      };
    })
  ];

  return rows.sort((a, b) => updatedAt(b) - updatedAt(a));
}
