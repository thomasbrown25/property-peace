const text = (component, long = true) =>
  (long
    ? component?.longText ?? component?.long_name
    : component?.shortText ?? component?.short_name) || '';

const componentTypes = (component) => {
  if (Array.isArray(component?.types)) return component.types;
  if (component?.types && typeof component.types[Symbol.iterator] === 'function') {
    return Array.from(component.types);
  }
  return [];
};

const firstComponentValue = (components, type, short = false) => {
  const component = components.find((item) => componentTypes(item).includes(type));
  return text(component, !short) || text(component, short);
};

const formattedStreet = (formattedAddress) =>
  String(formattedAddress || '').split(',')[0].trim();

const formattedZipCode = (formattedAddress) =>
  String(formattedAddress || '')
    .split(',')
    .slice(1)
    .flatMap((segment) => [...segment.matchAll(/\b\d{5}(?:-\d{4})?\b/g)].map((match) => match[0]))
    .at(-1) || '';

// Google can omit an address component for otherwise valid place details.
// Preserve the displayed street and ZIP in that case instead of replacing them
// with a partial value such as only the route name.
export function parseGoogleAddressComponents(addressComponents, formattedAddress = '') {
  const components = Array.isArray(addressComponents)
    ? addressComponents
    : Array.from(addressComponents || []);

  const streetNumber = firstComponentValue(components, 'street_number');
  const route = firstComponentValue(components, 'route');
  const componentStreet = [streetNumber, route].filter(Boolean).join(' ').trim();
  const fallbackStreet = formattedStreet(formattedAddress);
  const streetAddress = streetNumber && route
    ? componentStreet
    : fallbackStreet || componentStreet;

  const postalCode = firstComponentValue(components, 'postal_code');
  const postalSuffix = firstComponentValue(components, 'postal_code_suffix');
  const zipCode = postalCode
    ? postalSuffix && !postalCode.endsWith(`-${postalSuffix}`)
      ? `${postalCode}-${postalSuffix}`
      : postalCode
    : formattedZipCode(formattedAddress);

  return {
    streetAddress,
    city: firstComponentValue(components, 'locality')
      || firstComponentValue(components, 'postal_town')
      || firstComponentValue(components, 'sublocality')
      || firstComponentValue(components, 'sublocality_level_1'),
    state: firstComponentValue(components, 'administrative_area_level_1', true),
    zipCode,
  };
}
