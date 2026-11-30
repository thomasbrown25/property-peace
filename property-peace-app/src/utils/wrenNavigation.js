const ALLOWED_WREN_NAVIGATION_ROUTES = new Set([
  '/landlord/properties',
  '/landlord/finances?tab=payments',
  '/landlord/finances?tab=expenses',
  '/landlord/maintenances',
  '/landlord/leases',
  '/landlord/rent-collection',
  '/landlord/leases?view=overdue',
  '/landlord/leases?tab=tenants',
  '/landlord/listings',
  '/landlord/listings?tab=applications',
  '/landlord/urgent-messages',
  '/landlord/calendar',
  '/landlord/documents',
  '/landlord/vendors',
  '/landlord/checklists',
  '/landlord/announcements',
  '/landlord/chat'
]);

const WREN_NAVIGATION_ROUTE_TRANSLATIONS = new Map([
  ['/landlord/payments', '/landlord/finances?tab=payments']
]);

const detailRoutePatterns = [
  /^\/landlord\/maintenance\/[1-9]\d*$/,
  /^\/landlord\/leases\/[1-9]\d*$/,
  /^\/landlord\/leases\/[1-9]\d*\/(?:activity|payment-history|charges)$/,
  /^\/landlord\/(?:property|listings|tenants)\/[1-9]\d*$/,
  /^\/landlord\/checklists\/handoff\/[1-9]\d*$/,
  /^\/landlord\/listings\?tab=applications&applicationId=[1-9]\d*$/
];

const readField = (value, camel, pascal) => value?.[camel] ?? value?.[pascal];

export const safeWrenNavigationRoute = (route) => {
  if (typeof route !== 'string' || route.trim() !== route) return null;
  const canonicalRoute = WREN_NAVIGATION_ROUTE_TRANSLATIONS.get(route) ?? route;
  return ALLOWED_WREN_NAVIGATION_ROUTES.has(canonicalRoute) || detailRoutePatterns.some((pattern) => pattern.test(canonicalRoute))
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
