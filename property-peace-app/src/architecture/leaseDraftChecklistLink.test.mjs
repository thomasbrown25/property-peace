import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import test from 'node:test';
import { runInNewContext } from 'node:vm';

const source = (path) => readFileSync(new URL(path, import.meta.url), 'utf8');

test('saved lease lookup and linking operate on the original checklist ID', async () => {
  const calls = [];
  const checklist = { id: 27, conditionReportId: 91, items: [{ status: 'done' }] };
  const apiSource = source('../api/leaseTransitionChecklists.js').replace(/^import .+\r?\n/, '').replaceAll('export const ', 'const ');
  const { listLinkableTransitionChecklists, linkTransitionChecklistLease } = runInNewContext(
    `${apiSource}\n;({ listLinkableTransitionChecklists, linkTransitionChecklistLease });`,
    {
      axiosServices: {
        get: async (path, options) => {
          calls.push(['GET', path, { ...options.params }]);
          return { data: { success: true, data: [checklist] } };
        },
        put: async (path, body) => {
          calls.push(['PUT', path, { ...body }]);
          return { data: { success: true, data: { ...checklist, leaseId: body.leaseId } } };
        }
      }
    }
  );

  assert.deepEqual(await listLinkableTransitionChecklists(12, 'moveIn'), [checklist]);
  assert.deepEqual(await linkTransitionChecklistLease(27, 12), { ...checklist, leaseId: 12 });
  assert.deepEqual(calls, [
    ['GET', '/api/lease-transition-checklists/linkable', { leaseId: 12, phase: 'moveIn' }],
    ['PUT', '/api/lease-transition-checklists/27/lease', { leaseId: 12 }]
  ]);
});

test('draft save and standard lease setup offer linking only after lease persistence', () => {
  const drawer = source('../components/drawers/LeaseAddDrawer.jsx');
  const builder = source('../sections/lease-builder/LeaseSetupBuilder.jsx');
  assert.match(drawer, /if \(!response\.data\?\.success\) throw[\s\S]*?if \(isDraft\) \{[\s\S]*?setDraftLeaseId\(response\.data\.data\?\.id \?\? response\.data\.data\?\.Id\)/);
  assert.match(drawer, /<LeaseChecklistLinkPrompt\b[\s\S]*?leaseId=\{draftLeaseId\}/);
  assert.match(builder, /const result = await persistLeaseSetup\([\s\S]*?setSaved\(result\)/);
  assert.match(builder, /<LeaseChecklistLinkPrompt\b[\s\S]*?leaseId=\{saved\.id\}/);
});

test('starting from a selected lease checks for previous work before creating a checklist', () => {
  const workspace = source('../pages/landlord/lease-transition-checklists.jsx');
  const start = workspace.slice(workspace.indexOf('const start = async'), workspace.indexOf('  return (\n    <Stack'));
  assert.ok(/if \(activeLeaseId && !createNew\) \{\s*const candidates = await listLinkableTransitionChecklists\(activeLeaseId, phase\);[\s\S]*?if \(candidates\.length\) \{[\s\S]*?setPendingLink\([\s\S]*?return;[\s\S]*?await startTransitionChecklist/.test(start));
  assert.ok(/onStartNew=\{\(\) => \{ setPendingLink\(null\); void start\(pendingLink\.phase, true\); \}\}/.test(workspace));
});
