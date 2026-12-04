import { parseGoogleAddressComponents } from '../../utils/googleAddress.mjs';

const houseNumberPattern = /^(\d+[a-z]?(?:-\d+[a-z]?)?)\s+/i;
const streetSuffixes = { street: 'st', avenue: 'ave', boulevard: 'blvd', road: 'rd', drive: 'dr', lane: 'ln', court: 'ct', place: 'pl' };

const normalize = (value) => value.toLowerCase().replace(/\./g, '').replace(/[\s,]+/g, ' ').trim();
const normalizeStreet = (value) => normalize(value).replace(
  /\b(street|avenue|boulevard|road|drive|lane|court|place)(?=(?: (?:n|s|e|w|ne|nw|se|sw))?$)/,
  (suffix) => streetSuffixes[suffix]
);
const removeEnding = (value, suffix) =>
  suffix && value.endsWith(` ${suffix}`) ? value.slice(0, -(suffix.length + 1)) : value;

// Google Places returns longText/shortText (new API) or long_name/short_name (legacy API).
export function parseListingAddress(place, searchValue = '') {
  const components = place?.addressComponents || place?.address_components || [];
  const find = (type, short = false) => {
    const item = components.find((part) => part.types?.includes(type));
    return (short ? item?.shortText ?? item?.short_name : item?.longText ?? item?.long_name) || '';
  };
  const parsed = parseGoogleAddressComponents(components, place?.formattedAddress ?? place?.formatted_address);
  const address = {
    streetAddress: parsed.streetAddress,
    unit: find('subpremise'),
    city: parsed.city,
    state: parsed.state,
    zipCode: parsed.zipCode.match(/^\d{5}/)?.[0] || parsed.zipCode,
    country: find('country', true)
  };
  if (!searchValue.trim() || !address.streetAddress) return address;

  const input = normalize(searchValue).replace(/ (?:us|usa|united states(?: of america)?)$/, '');
  const selectedStreet = normalizeStreet(address.streetAddress);
  const houseNumber = searchValue.trim().match(houseNumberPattern)?.[1] || '';
  const routeOnly = !find('street_number') && (
    !houseNumberPattern.test(selectedStreet) || [find('route'), find('route', true)].some((route) => normalizeStreet(route) === selectedStreet)
  );
  const canAddHouseNumber = (street) => houseNumber && routeOnly && street.replace(houseNumberPattern, '') === selectedStreet;
  const matchesStreet = (street) => street === selectedStreet || canAddHouseNumber(street);
  const streetFromSearch = (value) => {
    const withoutStateCode = removeEnding(value, normalize(address.state));
    const withoutState = removeEnding(withoutStateCode, normalize(find('administrative_area_level_1')));
    return normalizeStreet(removeEnding(withoutState, normalize(address.city)));
  };

  const enteredZip = input.match(/ (\d{5})(?:-\d{4})?$/);
  let typedStreet = streetFromSearch(input);
  // Try the whole input first so a numbered road is not mistaken for a ZIP.
  if (enteredZip && !matchesStreet(typedStreet)) {
    const streetWithoutZip = streetFromSearch(input.slice(0, enteredZip.index));
    if (matchesStreet(streetWithoutZip)) {
      typedStreet = streetWithoutZip;
      address.zipCode = enteredZip[1];
    }
  }
  if (canAddHouseNumber(typedStreet)) {
    address.streetAddress = `${houseNumber} ${address.streetAddress}`;
  }
  return address;
}
