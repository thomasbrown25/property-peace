const ALLOWED_WREN_NAVIGATION_ROUTES = new Set([
  '/landlord/properties',
  '/landlord/finances',
  '/landlord/finances?tab=payments',
  '/landlord/finances?tab=expenses',
  '/landlord/maintenances',
  '/landlord/leases',
  '/landlord/rent-collection',
  '/landlord/leases?view=overdue',
  '/landlord/leases?view=renewals',
  '/landlord/leases?view=history',
  '/landlord/leases?view=notStarted',
  '/landlord/leases?view=active',
  '/landlord/leases?tab=tenants',
  '/landlord/leases?tab=agreements',
  '/landlord/tenants',
  '/landlord/listings',
  '/landlord/listings?tab=applications',
  '/landlord/urgent-messages',
  '/landlord/calendar',
  '/landlord/documents',
  '/landlord/vendors',
  '/landlord/checklists',
  '/landlord/announcements',
  '/landlord/chat',
  '/landlord/settings',
  '/landlord/settings?tab=payments',
  '/landlord/dashboard',
  '/landlord/portfolio-summary',
  '/landlord/activity',
  '/landlord/reports',
  '/landlord/reports/occupancy',
  '/landlord/reports/financial',
  '/landlord/accounting/tax-center',
  '/landlord/bookings',
  '/landlord/priorities',
  '/landlord/tools',
  '/landlord/help',
  '/landlord/notifications',
  '/landlord/appearance',
  '/landlord/property-add-workflow',
  '/landlord/leases/builder',
  '/landlord/maintenances/add',
  '/landlord/listings/add',
  '/landlord/expense/add-workflow',
  '/landlord/payments/record'
]);

const WREN_NAVIGATION_ROUTE_TRANSLATIONS = new Map([
  ['/landlord/payments', '/landlord/finances?tab=payments']
]);

const parameterizedRoutePatterns = [
  /^\/landlord\/maintenance\/[1-9]\d*$/,
  /^\/landlord\/leases\/[1-9]\d*$/,
  /^\/landlord\/leases\/[1-9]\d*\/(?:activity|payment-history|charges|edit|settings)$/,
  /^\/landlord\/(?:property|listings|tenants)\/[1-9]\d*$/,
  /^\/landlord\/listings\/[1-9]\d*\/(?:edit|settings|setup(?:\/(?:photos|terms|amenities|application))?)$/,
  /^\/landlord\/property\/[1-9]\d*\?tab=(?:maintenances|leases|tenants|payments|checklists|listings|applications|expenses|documents|settings)$/,
  /^\/landlord\/checklists\/handoff\/[1-9]\d*$/,
  /^\/landlord\/checklists\/property\/[1-9]\d*(?:\/unit\/[1-9]\d*)?\/checklist\/[1-9]\d*$/,
  /^\/landlord\/listings\?tab=applications&applicationId=[1-9]\d*$/,
  /^\/landlord\/leases\?(?:(?:view=(?:overdue|renewals|history|notStarted|active)|tab=agreements)&)?propertyId=[1-9]\d*$/,
  /^\/landlord\/leases\?view=renewals&days=(?:0|[1-9]\d{0,2})(?:&propertyId=[1-9]\d*)?$/,
  /^\/landlord\/finances\?(?:tab=(?:payments|expenses)&)?propertyId=[1-9]\d*$/,
  /^\/landlord\/finances\?tab=expenses&expenseId=[1-9]\d*$/,
  /^\/landlord\/maintenances\?propertyId=[1-9]\d*$/
];

const readField = (value, camel, pascal) => value?.[camel] ?? value?.[pascal];

export const safeWrenNavigationRoute = (route) => {
  if (typeof route !== 'string' || route.trim() !== route) return null;
  const canonicalRoute = WREN_NAVIGATION_ROUTE_TRANSLATIONS.get(route) ?? route;
  return ALLOWED_WREN_NAVIGATION_ROUTES.has(canonicalRoute) || parameterizedRoutePatterns.some((pattern) => pattern.test(canonicalRoute))
    ? canonicalRoute
    : null;
};

export const mapWrenNavigation = (value) => {
  if (!value || typeof value !== 'object') return null;
  const route = safeWrenNavigationRoute(readField(value, 'route', 'Route'));
  return route ? { route, explicit: readField(value, 'explicit', 'Explicit') === true } : null;
};

export const resolveWrenAutoNavigation = (value, isFullPage) => {
  const navigation = mapWrenNavigation(value);
  return navigation && (!isFullPage || navigation.explicit) ? navigation.route : null;
};
