const WREN_WORKFLOW_ROUTE_TRANSLATIONS = new Map([
  ['/landlord/payments', '/landlord/finances?tab=payments']
]);

const ALLOWED_WREN_WORKFLOW_ROUTES = new Set([
  '/landlord/dashboard',
  '/landlord/properties',
  '/landlord/checklists',
  '/landlord/finances',
  '/landlord/finances?tab=payments',
  '/landlord/maintenances',
  '/landlord/leases',
  '/landlord/leases?view=overdue',
  '/landlord/leases?tab=tenants',
  '/landlord/listings?tab=applications',
  '/landlord/urgent-messages'
]);

const readField = (value, camel, pascal) => value?.[camel] ?? value?.[pascal];

export const safeWrenWorkflowRoute = (route) => {
  if (typeof route !== 'string') return null;
  const canonicalRoute = WREN_WORKFLOW_ROUTE_TRANSLATIONS.get(route) ?? route;
  return ALLOWED_WREN_WORKFLOW_ROUTES.has(canonicalRoute) ? canonicalRoute : null;
};

export const mapWrenSource = (source) => ({
  kind: String(readField(source, 'kind', 'Kind') || '').slice(0, 40),
  label: String(readField(source, 'label', 'Label') || 'Property Peace data').slice(0, 80),
  workflowRoute: safeWrenWorkflowRoute(readField(source, 'workflowRoute', 'WorkflowRoute')),
  recordReference: readField(source, 'recordReference', 'RecordReference') || null,
  retrievedAtUtc: readField(source, 'retrievedAtUtc', 'RetrievedAtUtc') || null
});
