// Keep primary destinations separate from the secondary tools in More.
export const landlordPrimaryLinks = [
  { label: 'Dashboard', to: '/landlord/dashboard' },
  { label: 'Messages', to: '/landlord/chat' },
  { label: 'Properties', to: '/landlord/properties' },
  { label: 'Payments', to: '/landlord/finances?tab=payments' },
  { label: 'Maintenance', to: '/landlord/maintenances' },
];

export const landlordMoreLinks = [
  { label: 'Wren AI', to: '/landlord/ai-center' },
  { label: 'Tenants', to: '/landlord/tenants' },
  { label: 'Leases', to: '/landlord/leases' },
  { label: 'Documents', to: '/landlord/documents' },
  { label: 'Calendar', to: '/landlord/calendar' },
  { label: 'Listings', to: '/landlord/listings' },
  { label: 'Bookings', to: '/landlord/bookings' },
  { label: 'Reports', to: '/landlord/reports' },
  { label: 'Settings', to: '/landlord/settings' },
  { label: 'Help', to: '/landlord/help' }
];

export function activeLandlordPrimaryLink(pathname = '', search = '') {
  if (pathname === '/landlord' || pathname === '/landlord/dashboard') {
    return new URLSearchParams(search).get('tab') === 'calendar' ? 'More' : 'Dashboard';
  }
  if (/^\/landlord\/chat(\/|$)/.test(pathname)) return 'Messages';
  if (/^\/landlord\/(properties|property|unit)(\/|$)/.test(pathname)) return 'Properties';
  if (/^\/landlord\/(maintenances|maintenance)(\/|$)/.test(pathname)) return 'Maintenance';
  if (/^\/landlord\/(finances|accounting|expenses|payments)(\/|$)/.test(pathname)) return 'Payments';
  return pathname.startsWith('/landlord/') ? 'More' : null;
}
