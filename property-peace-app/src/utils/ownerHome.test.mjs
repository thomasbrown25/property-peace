import test from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { fileURLToPath } from 'node:url';
import { dirname, resolve } from 'node:path';
import { getOwnerAttentionItems, getOwnerNextStep, getOwnerProperties, getPropertyMonthRent } from './ownerHome.js';
import { buildTodayReminders } from './taskWorkspace.js';

const root = resolve(dirname(fileURLToPath(import.meta.url)), '..');
const source = (path) => readFileSync(resolve(root, path), 'utf8');

test('next step uses actual today reminder, and never invents a booking action', () => {
  assert.deepEqual(getOwnerNextStep({ reminders: [{ title: 'Inspect water heater', type: 'maintenance' }], properties: [] }), {
    title: 'Inspect water heater', label: 'Scheduled for today', href: '/landlord/maintenances'
  });
  assert.equal(getOwnerNextStep({ reminders: [], properties: [{ id: 'p1' }] }), null);
});

test('rent due Open targets the specific lease, with a safe fallback when its id is unavailable', () => {
  assert.deepEqual(getOwnerNextStep({ reminders: [{ title: 'Rent due · Elm House', type: 'rent', leaseId: 'lease/30' }] }), {
    title: 'Rent due · Elm House', label: 'Scheduled for today', href: '/landlord/leases/lease%2F30'
  });
  assert.equal(getOwnerNextStep({ reminders: [{ title: 'Rent due', type: 'rent' }] }).href, '/landlord/dashboard?tab=tasks');

  const now = new Date(2026, 10, 1, 12);
  const reminders = buildTodayReminders({ properties: [{ id: 1, name: '2325 W Arbors Dr', units: [
    { id: 2, lease: { id: 42, isActive: true, startDate: '2026-01-01', endDate: '2027-01-01', rentDueDay: 1 } }
  ] }] }, now);
  assert.equal(getOwnerNextStep({ reminders }).href, '/landlord/leases/42');
});

test('an empty or loading portfolio never creates a task card without a reminder', () => {
  assert.equal(getOwnerNextStep({ properties: [], propertiesLoading: true }), null);
  assert.equal(getOwnerNextStep({ properties: [], propertiesError: true }), null);
  assert.equal(getOwnerNextStep({ properties: [] }), null);
});

test('needs attention prioritizes urgent maintenance and real overdue rent while preserving today’s reminder', () => {
  const items = getOwnerAttentionItems({
    maintenanceRequests: [
      { Id: 8, Title: 'Repair furnace', Priority: 'high', Status: 'inProgress' },
      { id: 9, priority: 'high', status: 'resolved' },
      { id: 10, priority: 'medium', status: 'submitted' }
    ],
    rentSummary: { expectedThisMonth: 1200, collectedThisMonth: 1200, overdue: 350 },
    reminders: [
      { title: 'Rent due · Elm House', type: 'rent', leaseId: 'lease/30' },
      { title: 'Check smoke alarm', type: 'maintenance' }
    ]
  });

  assert.deepEqual(items, [
    { key: 'urgent-maintenance', label: '1 urgent maintenance request', detail: 'Repair furnace', href: '/landlord/maintenance/8' },
    { key: 'overdue-rent', label: '$350.00 in overdue rent', href: '/landlord/leases?view=overdue' },
    { key: 'scheduled-today', label: 'Rent due · Elm House', detail: 'Scheduled for today', href: '/landlord/leases/lease%2F30' }
  ]);
  assert.deepEqual(getOwnerAttentionItems({ rentSummary: { expectedThisMonth: 1200, collectedThisMonth: 0, overdue: 0 } }), []);
  assert.deepEqual(getOwnerAttentionItems({ rentSummary: { propertyId: 1, expectedThisMonth: 1200, collectedThisMonth: 0, overdue: 1200 } }), []);
});

test('needs attention groups leases ending within 90 days and distinguishes long-term vacancies from other units', () => {
  const now = new Date('2026-11-29T22:00:00Z');
  const currentLease = { isActive: true, startDate: '2026-01-01' };
  const items = getOwnerAttentionItems({
    properties: [
      { id: 1, name: 'Oak', units: [
        { id: 11, lease: { ...currentLease, id: 101, endDate: '2026-11-29' } },
        { id: 12, leases: [{ ...currentLease, id: 102, endDate: '2027-02-27' }] },
        { id: 13, lease: { ...currentLease, id: 103, endDate: '2027-02-28' } }
      ] },
      { Id: 2, Name: 'Elm', Units: [{ Id: 21, Lease: { ...currentLease, IsDeleted: true } }] },
      { id: 3, units: [{ id: 31, rentalMode: 'shortTerm' }] },
      { id: 4, units: [{ id: 41, leases: [{ ...currentLease, startDate: '2026-12-15' }] }] },
      { id: 5, isActive: false, units: [{ id: 51 }] },
      { id: 6, units: [{ id: 61, status: 'draft' }] },
      { id: 7, units: [] }
    ]
  }, now);

  assert.deepEqual(items, [
    { key: 'expiring-leases', label: '2 leases expiring soon', detail: undefined, href: '/landlord/leases?view=renewals' },
    { key: 'unleased-properties', label: '2 properties without active leases', detail: undefined, href: '/landlord/properties' }
  ]);
});

test('property rows support PascalCase data and address fallbacks', () => {
  assert.deepEqual(getOwnerProperties([{ Id: 'A', Name: 'Oak', Units: [{ Id: 'U', rentalMode: 'shortTerm' }] }]), [
    { id: 'A', name: 'Oak', address: '', imageUrl: null, original: { Id: 'A', Name: 'Oak', Units: [{ Id: 'U', rentalMode: 'shortTerm' }] }, isSingleUnit: false, activeLeaseCount: 0, href: '/landlord/property/A', shortStayHref: '/landlord/property/A/unit/U/short-stay' }
  ]);
  assert.deepEqual(getOwnerProperties([{ id: 'B', streetAddress: '12 Elm', units: [{ id: 'V', rentalMode: 'LongTerm' }] }]), [
    { id: 'B', name: '12 Elm', address: '12 Elm', imageUrl: null, original: { id: 'B', streetAddress: '12 Elm', units: [{ id: 'V', rentalMode: 'LongTerm' }] }, isSingleUnit: false, activeLeaseCount: 0, href: '/landlord/property/B', shortStayHref: null }
  ]);
});

test('today uses the branded house and building artwork with matching fallback icons', () => {
  const properties = getOwnerProperties([
    { id: 1, propertyType: 'single-family' },
    { id: 2, PropertyType: 'SingleFamily' },
    { id: 3, propertyType: 'MultiFamily', units: [{ id: 1 }] },
    { id: 4, PropertyType: 'Apartment' },
    { id: 5 }
  ]);

  assert.deepEqual(properties.map(({ id, isSingleUnit }) => [id, isSingleUnit]), [[1, true], [2, true], [3, false], [4, false], [5, false]]);
  const home = source('sections/landlord/dashboard/OwnerTodayHome.jsx');
  assert.match(home, /const propertyIcon = property\.isSingleUnit \? 'house' : 'properties'/);
  assert.match(home, /<BrandedIcon name=\{propertyIcon\}[^\n]*fallback=\{<AppIcon name=\{propertyIcon\}/);
});

test('today properties put active leases first and sort names alphabetically within each group', () => {
  const active = { isActive: true, startDate: '2020-01-01' };
  const inactive = { isActive: false, startDate: '2020-01-01' };
  const properties = [
    { id: 1, name: 'Zebra', units: [{ lease: inactive }] },
    { id: 2, name: 'Maple', units: [{ lease: active }] },
    { id: 3, name: 'apple', units: [] },
    { id: 4, name: 'Birch', units: [{ lease: active }] },
    { id: 5, name: 'Elm', units: [{ lease: { ...active, endDate: '2020-02-01' } }] }
  ];
  assert.deepEqual(getOwnerProperties(properties).map(({ name, activeLeaseCount }) => [name, activeLeaseCount]), [
    ['Birch', 1], ['Maple', 1], ['apple', 0], ['Elm', 0], ['Zebra', 0]
  ]);
  assert.deepEqual(properties.map(({ name }) => name), ['Zebra', 'Maple', 'apple', 'Birch', 'Elm']);
});

test('property month rent uses scoped period allocations, not lifetime or other-property payments', () => {
  const records = [
    { propertyId: 1, leaseId: 10, currentMonthExpected: 1200, currentMonthCollected: 300, collectedLifetime: 5000 },
    { PropertyId: 1, LeaseId: 11, CurrentMonthExpected: 800, CurrentMonthCollected: 800 },
    { propertyId: 2, leaseId: 12, currentMonthExpected: 400, currentMonthCollected: 400 }
  ];
  assert.deepEqual(getPropertyMonthRent(1, records), { expected: 2000, paid: 1100, percent: 55 });
  assert.deepEqual(getPropertyMonthRent(2, records), { expected: 400, paid: 400, percent: 100 });
  assert.deepEqual(getPropertyMonthRent(3, records), { expected: 0, paid: 0, percent: 0 });
  assert.equal(getPropertyMonthRent(1, [], true), null);
  assert.equal(getPropertyMonthRent(1, [{ propertyId: 1, rentAmount: 1200 }]), null);
  assert.deepEqual(getPropertyMonthRent(1, [{ propertyId: 1, currentMonthExpected: 0, currentMonthCollected: 0 }]), { expected: 0, paid: 0, percent: 0 });
});

test('rent API exposes the same period allocation per lease used for the portfolio summary', () => {
  const dto = readFileSync(resolve(root, '../../property-peace-api/Dtos/RentCollection/RentRecordDto.cs'), 'utf8');
  const service = readFileSync(resolve(root, '../../property-peace-api/Services/RentCollectionService/RentCollectionService.cs'), 'utf8');
  assert.match(dto, /CurrentMonthExpected/);
  assert.match(dto, /CurrentMonthCollected/);
  assert.match(service, /CurrentMonthExpected = RentCalculator\.ExpectedForLease\(l, startOfMonth, endOfMonth\)/);
  assert.match(service, /CurrentMonthCollected = RentCalculator\.CollectedForPeriod\(l, leasePaymentList, startOfMonth, endOfMonth\)/);
});

test('today shows No lease instead of zero figures and a visible gray zero-collected track', () => {
  const home = source('sections/landlord/dashboard/OwnerTodayHome.jsx');
  assert.match(home, /property\.activeLeaseCount === 0\s*\?\s*<Typography[^>]*>No lease<\/Typography>/);
  assert.match(home, /bgcolor: rent\.paid === 0 \? theme\.palette\.grey\[theme\.palette\.mode === 'dark' \? 700 : 300\]/);
});

test('today property list links the property name and shows rent paid and due date columns', () => {
  const home = source('sections/landlord/dashboard/OwnerTodayHome.jsx');
  const overview = source('pages/landlord/dashboard-overview.jsx');
  assert.match(home, /to=\{property\.href\}[\s\S]*?\{property\.name\}/);
  assert.match(home, /Rent paid/);
  assert.match(home, /LinearProgress/);
  assert.match(home, /Next rent due/);
  assert.match(home, /getPropertyRentDueDate/);
  assert.doesNotMatch(home, /PropertyOperations/);
  assert.match(overview, /rentRecords=\{rentRecords\}/);
});

test('today home keeps workspaces outside the dashboard overview', () => {
  const home = source('sections/landlord/dashboard/OwnerTodayHome.jsx');
  assert.doesNotMatch(home, /View tasks|Owner workspaces|>Workspaces<|workspaceLinks/);
});

test('overview puts sparse owner home first and keeps advanced cards behind a settings-controlled disclosure', () => {
  const overview = source('pages/landlord/dashboard-overview.jsx');
  const home = source('sections/landlord/dashboard/OwnerTodayHome.jsx');
  assert.match(overview, /<OwnerTodayHome[\s\S]*?<Collapse\s+in=\{operationsOpen\}/);
  assert.match(overview, /<Portfolio properties=\{properties\}/);
  assert.match(overview, /<MoneySummary/);
  assert.doesNotMatch(home, /aria-expanded=\{operationsOpen\}/);
  assert.match(source('pages/landlord/dashboard.jsx'), /calendar: CalendarPage,[\s\S]*tasks: TasksPage/);
  for (const route of ["landlord/properties'", "landlord/leases'", "landlord/maintenances'", "landlord/reports'", "landlord/property\/:propertyId\/unit\/:unitId\/short-stay'"]) {
    assert.ok(source('routes/MainRoutes.jsx').includes(route), `unrouted ${route}`);
  }
});
