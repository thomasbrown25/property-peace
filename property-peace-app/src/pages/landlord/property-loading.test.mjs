import test from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';

const source = readFileSync(new URL('./property.jsx', import.meta.url), 'utf8');
const fetchHook = readFileSync(new URL('../../hooks/useFetchProperty.js', import.meta.url), 'utf8');
const propertyActions = readFileSync(new URL('../../store/property/property.action.js', import.meta.url), 'utf8');

test('property detail waits for the route-specific property before rendering empty-state fields', () => {
  assert.match(source, /const propertyReady = !organizationLoading && detailReady && propertyMatchesRoute && propertyMatchesOrganization;/);
  assert.match(source, /if \(!propertyReady\) \{[\s\S]*?Loading property/);
  assert.match(source, /<PropertyHeader[\s\S]*?property=\{selectedProperty\}/);
});

test('property detail exposes a retry only after its request has failed', () => {
  assert.match(source, /const propertyFailedToLoad = !organizationLoading && propertyLoadError;/);
  assert.match(source, /Unable to load this property/);
  assert.match(source, /onClick=\{\(\) => void refetchProperty\(\)\}/);
});

test('only the latest property request may update the shared selected property', () => {
  assert.match(propertyActions, /let _latestPropertyRequestId = 0;/);
  assert.match(propertyActions, /const requestId = \+\+_latestPropertyRequestId;/);
  assert.match(propertyActions, /if \(requestId !== _latestPropertyRequestId\) return \{ success: true, stale: true, data: response\.data\.data \};/);
  assert.match(propertyActions, /if \(requestId !== _latestPropertyRequestId\) return \{ success: false, stale: true, error \};/);
  assert.match(fetchHook, /const scopeKey = propertyId \? `\$\{organizationId \?\? 'unscoped'\}:\$\{propertyId\}` : null;/);
  assert.match(fetchHook, /getPropertyById\(propertyId, organizationId\)/);
  assert.match(source, /const canHandleAction = propertyReady && supportedAction;/);
});

test('a late property refresh cannot overwrite a newer response for the same property', async () => {
  const requests = [];
  const updates = [];
  const useFetchProperty = new Function(
    'useCallback', 'useEffect', 'useRef', 'useState', 'useDispatch', 'useSelector', 'getPropertyById', 'selectProperty', 'selectProperties',
    `${fetchHook.replace(/^import .+$/gm, '').replace('export default ', '')}\nreturn useFetchProperty;`
  )(
    (callback) => callback,
    () => {},
    (current) => ({ current }),
    (initial) => [initial, (next) => updates.push(next)],
    () => () => new Promise((resolve) => requests.push(resolve)),
    () => null,
    () => {},
    () => {},
    () => {}
  );
  const { refetch } = useFetchProperty('14', 7);
  const older = refetch();
  const newer = refetch();
  requests[1]({ success: true, data: { id: 14, name: 'Current name' } });
  await newer;
  requests[0]({ success: true, data: { id: 14, name: 'Old name' } });
  await older;

  assert.deepEqual(updates.filter(Boolean).map((update) => update.property.name), ['Current name']);
});
