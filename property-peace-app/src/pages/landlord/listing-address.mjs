import { parseGoogleAddressComponents } from '../../utils/googleAddress.mjs';

// Google Places returns longText/shortText (new API) or long_name/short_name (legacy API).
export function parseListingAddress(place) {
  const components = place?.addressComponents || place?.address_components || [];
  const find = (type, short = false) => {
    const item = components.find((part) => part.types?.includes(type));
    return (short ? item?.shortText ?? item?.short_name : item?.longText ?? item?.long_name) || '';
  };
  const parsed = parseGoogleAddressComponents(components, place?.formattedAddress ?? place?.formatted_address);
  return {
    streetAddress: parsed.streetAddress,
    unit: find('subpremise'),
    city: parsed.city,
    state: parsed.state,
    zipCode: parsed.zipCode.match(/^\d{5}/)?.[0] || parsed.zipCode,
    country: find('country', true)
  };
}
