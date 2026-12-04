import assert from 'node:assert/strict';
import { readFile } from 'node:fs/promises';
import test from 'node:test';
import { unstable_serialize } from 'swr';

const source = (relativePath) => readFile(new URL(`../${relativePath}`, import.meta.url), 'utf8');

test('Dashboard and Leases read the same scoped collection data', async () => {
  const dashboardOverview = await source('pages/landlord/dashboard-overview.jsx');
  const leases = await source('pages/landlord/leases.jsx');

  assert.match(dashboardOverview, /useFetchRentCollection\(null, false, true\)/);
  assert.match(leases, /useFetchRentCollection\(rentPropertyId, false, true\)/);
  assert.match(leases, /const overdue = getOverdueRent\(rentSummary\)/);
});

test('rent requests isolate portfolio, property, organization, and finance revisions', async () => {
  const hook = await source('hooks/useFetchRentCollection.js');
  const requests = [];
  let scope;
  const useRentCollection = new Function(
    'useSWR', 'useAuth', 'useOrganization', 'useDrawer', 'useSelector', 'selectProperty', 'useCallback', 'axiosServices',
    `${hook.replace(/^import .+$/gm, '').replace('export default ', '')}\nreturn useFetchRentCollection;`
  )(
    (key, fetcher) => {
      scope = key;
      if (key) requests.push(fetcher(key));
      return {};
    },
    () => ({ isLoggedIn: true, user }),
    () => ({ currentOrganization: { id: organizationId } }),
    () => ({ financeMutationVersion }),
    () => ({ id: 42 }),
    () => {},
    (callback) => callback,
    { get: async (url, config) => { requestsSent.push({ url, ...config }); return { data: { data: {} } }; } }
  );
  const requestsSent = [];
  let user = { id: 3, roles: ['Landlord'] };
  let organizationId = 7;
  let financeMutationVersion = 0;
  const keyFor = (...args) => {
    useRentCollection(...args);
    return unstable_serialize(scope);
  };

  const dashboard = keyFor(null, false, true);
  assert.equal(keyFor(null, false, true), dashboard);
  assert.notEqual(keyFor(42, false, true), dashboard);
  assert.equal(keyFor(null), keyFor(42, false, true));
  financeMutationVersion += 1;
  const afterPayment = keyFor(null, false, true);
  assert.notEqual(afterPayment, dashboard);
  organizationId = 9;
  assert.notEqual(keyFor(null, false, true), afterPayment);
  user = { id: 4, roles: ['Tenant'] };
  assert.equal(keyFor(null, false, true), '');

  await Promise.all(requests);
  assert.deepEqual(requestsSent[0], {
    url: '/api/rent-collection', headers: { 'X-Organization-Id': '7' }, params: { lifetime: false }
  });
  assert.deepEqual(requestsSent[2].params, { lifetime: false, propertyId: '42' });
  assert.equal(requestsSent.at(-1).headers['X-Organization-Id'], '9');
});
